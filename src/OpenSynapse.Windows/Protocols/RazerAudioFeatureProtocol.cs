using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerAudioFeatureProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-audio-feature").Object("standard", "nommo", "marci");
    private static readonly PackJson Nommo = Data["nommo"].Object("products", "reportId", "profile", "presets", "commands", "bassLevels");
    private static readonly PackJson Marci = Data["marci"].Object("product", "reportId", "profile", "usagePage", "usage",
        "presets", "commands", "minimumWaitMs", "checksumStart", "checksumEndExclusive", "haptics");
    private static readonly ushort MarciId = Marci["product"].HexId(), Page = Marci["usagePage"].HexId(), Usage = Marci["usage"].HexId();
    private static readonly byte NommoReport = Nommo["reportId"].Byte(), MarciReport = Marci["reportId"].Byte(),
        NommoProfile = Nommo["profile"].Byte(), MarciProfile = Marci["profile"].Byte();
    private static readonly int BassLevels = Nommo["bassLevels"].Integer(2, 7);
    private static readonly HashSet<ushort> NommoIds = Nommo["products"].Array(1, 16).Select(p => p.HexId()).ToHashSet();
    private static readonly HashSet<byte> NommoPresets = Nommo["presets"].Array(1, 16).Select(p => p.Byte()).ToHashSet(),
        MarciPresets = Marci["presets"].Array(1, 16).Select(p => p.Byte()).ToHashSet();
    private static readonly int Start = Marci["checksumStart"].Integer(1, 88);
    private static readonly HidReportChecksum Checksum = new(true, Start, Marci["checksumEndExclusive"].Integer(Start + 1, 89));
    private static readonly TimeSpan MinimumWait = TimeSpan.FromMilliseconds(Marci["minimumWaitMs"].Integer(1, 1000));
    private static readonly Dictionary<(byte, byte), string> NommoCommands = LoadCommands(Nommo), MarciCommands = LoadCommands(Marci);

    private static Dictionary<(byte, byte), string> LoadCommands(PackJson product)
    {
        var commands = new Dictionary<(byte, byte), string>();
        foreach (var entry in Data["standard"].Array(1, 32).Concat(product["commands"].Array(1, 32)))
        {
            var name = entry.Identifier();
            var command = RazerProtocol25FeatureProtocol.Command(name);
            commands.Add((command.Class, command.Id), name);
        }
        if (product.Has("haptics"))
        {
            var table = RazerHapticsProtocol.Definition["interhaptics"];
            foreach (var entry in product["haptics"].Array(1, 32))
                commands.Add((RazerHapticsAccessoryProtocol.CommandClass, table[entry.Text()].Byte()), "haptics");
        }
        return commands;
    }

    internal static bool IsNommoV2(ushort productId) => NommoIds.Contains(productId);
    internal static bool IsMarci(ushort? productId) => productId == MarciId;
    internal static bool HasProductCapabilities(ushort productId) => IsNommoV2(productId) || IsMarci(productId);
    internal static bool SupportsHidEqBands(ushort productId) => IsMarci(productId);
    internal static byte? ReportIdFor(ushort productId) => IsNommoV2(productId) ? NommoReport : IsMarci(productId) ? MarciReport : null;
    internal static TimeSpan WaitFor(ushort productId, TimeSpan wait) => IsMarci(productId) && wait < MinimumWait ? MinimumWait : wait;
    internal static bool IsSupportedPreset(ushort productId, byte preset) => !HasProductCapabilities(productId) ||
        (IsNommoV2(productId) ? NommoPresets : MarciPresets).Contains(preset);

    internal static void ValidatePreset(ushort productId, byte preset)
    {
        if (!IsSupportedPreset(productId, preset))
            throw new ArgumentOutOfRangeException(nameof(preset), "The EQ preset is not supported by this product.");
    }

    internal static void ValidateEqBands(ushort productId, int count)
    {
        if (!HasProductCapabilities(productId)) return;
        if (!SupportsHidEqBands(productId))
            throw new NotSupportedException("Nommo V2 equalizer bands are controlled by THX, not HID audio.");
        if (count != RazerProtocol25FeatureProtocol.Command("set-eq-10-band").Size - 1)
            throw new ArgumentException("Marci requires ten EQ bands.", nameof(count));
    }

    internal static void ValidateBass(ushort productId, byte level)
    {
        if (!HasProductCapabilities(productId)) return;
        if (!IsNommoV2(productId))
            throw new NotSupportedException("Marci does not expose this HID bass control.");
        if (level < 1 || level > BassLevels)
            throw new ArgumentOutOfRangeException(nameof(level), "Nommo V2 bass must be between 1 and 7.");
    }

    // Persisted/UI bass is a percentage; the Nommo firmware accepts seven discrete levels.
    internal static byte EncodeNommoBass(double percent) =>
        (byte)Math.Clamp(1 + (int)Math.Round(percent * (BassLevels - 1) / 100), 1, BassLevels);
    internal static double DecodeNommoBass(byte level) => Math.Clamp((level - 1) * 100d / (BassLevels - 1), 0, 100);

    internal static byte EncodeMarciEqBand(double decibels)
    {
        if (!double.IsFinite(decibels) || decibels < -12.8 || decibels > 12.7)
            throw new ArgumentOutOfRangeException(nameof(decibels));
        // Match Math.round in rzDevice25MarciT1, including negative half steps.
        return unchecked((byte)(sbyte)Math.Floor(decibels * 10 + 0.5));
    }

    internal static double DecodeMarciEqBand(byte value) => unchecked((sbyte)value) / 10d;

    private static Dictionary<(byte, byte), string> Commands(ushort productId) => IsNommoV2(productId) ? NommoCommands : MarciCommands;

    internal static bool SupportsCommand(ushort productId, byte commandClass, byte commandId) =>
        !HasProductCapabilities(productId) || Commands(productId).ContainsKey((commandClass, commandId));

    internal static void PrepareAudioCommand(ushort productId, Span<byte> report)
    {
        if (!HasProductCapabilities(productId)) return;
        if (!Commands(productId).TryGetValue((report[7], report[8]), out var command))
            throw new NotSupportedException($"PID {productId:X4} does not expose HID audio command {report[7]:X2}:{report[8]:X2}.");
        if (command is "eq-preset" or "set-eq-preset")
        {
            report[9] = IsNommoV2(productId) ? NommoProfile : MarciProfile;
            if (command == "set-eq-preset") ValidatePreset(productId, report[10]);
        }
        if (command == "set-bass") ValidateBass(productId, report[10]);
        if (command is "eq-10-band" or "set-eq-10-band") ValidateEqBands(productId, report[6] - 1);
        report[89] = RazerFeatureReport.CalculateCrc(report);
    }

    // rzDevice25MarciT1 uses the consumer-control feature collection; FF14 is Chroma.
    internal static bool MatchesInterface(
        ushort productId, ushort featureReportLength, ushort usagePage, ushort usage,
        IReadOnlySet<byte>? featureReportIds = null) =>
        featureReportLength == RazerFeatureReport.Length &&
        (!IsMarci(productId) || (usagePage == Page && usage == Usage));

    // Parser metadata is positive evidence, not a prerequisite for the established JS route.
    internal static int InterfaceEvidenceRank(ushort productId, IReadOnlySet<byte>? featureReportIds) =>
        ReportIdFor(productId) is not { } reportId ? 0 :
        featureReportIds?.Contains(reportId) == true ? 2 :
        featureReportIds is null ? 1 : 0;

    internal static void PrepareRequest(ushort productId, Span<byte> report)
    {
        RazerFeatureReport.ValidatePreparedRequest(report);
        if (ReportIdFor(productId) is { } id) report[0] = id;
        if (IsMarci(productId)) report[89] = Checksum.Calculate(report);
    }

    internal static void ValidatePreparedRequest(ushort productId, ReadOnlySpan<byte> report)
    {
        if (!IsMarci(productId))
        {
            RazerFeatureReport.ValidatePreparedRequest(report);
            return;
        }

        if (report.Length != RazerFeatureReport.Length || report[0] != MarciReport ||
            report[89] != Checksum.Calculate(report))
        {
            throw new ArgumentException("Prepared Marci feature request is invalid.", nameof(report));
        }

        // Reuse the standard header/length checks after validating Marci's wire checksum.
        Span<byte> standard = stackalloc byte[RazerFeatureReport.Length];
        report.CopyTo(standard);
        standard[89] = RazerFeatureReport.CalculateCrc(standard);
        RazerFeatureReport.ValidatePreparedRequest(standard);
    }

    internal static bool MatchesMarciResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        request.Length == RazerFeatureReport.Length &&
        response.Length == RazerFeatureReport.Length &&
        request[0] == MarciReport && response[0] == MarciReport &&
        response[2] == request[2] && response[6] <= 80 &&
        response[7] == request[7] && response[8] == request[8];
}
