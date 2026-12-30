using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum FeatureReplyDisposition { Success, ReadAgain, SendAgain, Unsupported, Failed }

/// <summary>
/// Protocol 25 audio devices that use a 64/65-byte feature report instead of the
/// legacy 91-byte report. The envelope keeps the same byte offsets; only the report
/// length, report id and checksum position change.
/// </summary>
internal static class RazerProtocol25FeatureProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-protocol25");
    private static readonly HidShortFeatureFrame Frame = new(Definition["frame"], RazerFeatureReport.Length);
    private static readonly Dictionary<string, HidShortFeatureFrame.Variant> Variants = Definition["variants"].Element
        .EnumerateObject().ToDictionary(x => x.Name, x => Frame.ParseVariant(Definition["variants"][x.Name]));
    private static readonly HidShortFeatureFrame.Variant Standard = Variants["standard"];
    private static readonly Dictionary<ushort, HidShortFeatureFrame.Variant> ProductVariants = Definition["productVariants"].Element
        .EnumerateObject().ToDictionary(x => Convert.ToUInt16(x.Name, 16), x => Variants[Definition["productVariants"][x.Name].Identifier()]);
    private static readonly Dictionary<string, HidFeatureCommand> Commands = Definition["commands"].Element
        .EnumerateObject().ToDictionary(x => x.Name, x => HidFeatureCommand.Parse(Definition["commands"][x.Name]));
    private static readonly PackJson Status = Definition["status"].Object("offset", "success", "readAgain", "sendAgain", "unsupported");
    private static readonly int StatusOffset = Status["offset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly Dictionary<byte, FeatureReplyDisposition> Statuses = LoadStatuses();
    private static readonly PackJson CarolSelector = Definition["carolSelectorEcho"].Object(
        "classOffset", "commandOffset", "selectorOffset", "wholeClass", "subsetClass", "commands");
    private static readonly int CarolClassOffset = CarolSelector["classOffset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly int CarolCommandOffset = CarolSelector["commandOffset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly int CarolSelectorOffset = CarolSelector["selectorOffset"].Integer(1, Standard.Length - 3);
    private static readonly byte CarolWholeClass = CarolSelector["wholeClass"].Byte();
    private static readonly byte CarolSubsetClass = CarolSelector["subsetClass"].Byte();
    private static readonly HashSet<byte> CarolSelectorCommands = CarolSelector["commands"].Array(1, 256).Select(x => x.Byte()).ToHashSet();

    internal static byte ReportIdFor(ushort productId) => VariantFor(productId).ReportId;

    internal static int ReportLengthFor(ushort productId) => VariantFor(productId).Length;

    internal static bool AcceptsLength(int length) => Frame.AcceptsLength(length);

    internal static HidFeatureCommand Command(string name) => Commands[name];

    internal static byte[] CreateCommand(byte transactionId, string name, params byte[] arguments)
    {
        var command = Command(name);
        return RazerFeatureReport.CreateRequest(transactionId, command.Size, command.Class, command.Id, arguments);
    }

    internal static bool UsesTenBandEqualizer(ushort productId) =>
        productId is 0x0532 or 0x0548 or 0x05A3 || RazerCarolAudioProtocol.IsSupported(productId);

    internal static bool SupportsHidEqualizer(ushort productId) =>
        productId is 0x0532 or 0x0548 or 0x05A3 or 0x058E or 0x05A6 or 0x058C ||
        RazerCarolAudioProtocol.IsSupported(productId);

    internal static bool SupportsHidBass(ushort productId) =>
        productId is 0x0532 or 0x0548 or 0x05A3 or 0x058E or 0x05A6;

    internal static bool SupportsHidMicrophone(ushort productId) =>
        productId is 0x056A or 0x056F or 0x058E or 0x05A6 or 0x058C;

    internal static bool SupportsHidMicVolume(ushort productId) =>
        productId is 0x058E or 0x05A6 or 0x058C;

    internal static bool SupportsHidAudioInput(ushort productId) =>
        productId is 0x056F or 0x058E or 0x05A6;

    internal static bool UsesNoaEqualizer(ushort productId) => productId is 0x0532 or 0x0548 or 0x05A3;

    // Noa uses a percentage scale: 50 is flat. Match the middleware's floor/ceil pair.
    internal static byte EncodeNoaEqBand(double decibels) => double.IsFinite(decibels)
        ? (byte)Math.Floor((Math.Clamp(decibels, -12, 12) + 12) * 100 / 24)
        : throw new ArgumentOutOfRangeException(nameof(decibels));

    internal static double DecodeNoaEqBand(byte level) => level <= 100
        ? Math.Ceiling(level * 24d / 100 - 12)
        : throw new InvalidDataException($"Invalid Noa EQ level: {level}.");

    internal static byte[] CreateRequest(ushort productId, byte[] report91)
    {
        ArgumentNullException.ThrowIfNull(report91);
        return Frame.Encode(VariantFor(productId), report91);
    }

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        Frame.Matches(request, response);

    internal static bool TryReadPayload(ReadOnlySpan<byte> response, out ReadOnlySpan<byte> payload) =>
        Frame.TryReadPayload(response, out payload);

    internal static byte GetStatus(ReadOnlySpan<byte> response) => response[StatusOffset];

    internal static FeatureReplyDisposition Disposition(ReadOnlySpan<byte> response) =>
        Statuses.GetValueOrDefault(GetStatus(response), FeatureReplyDisposition.Failed);

    internal static bool MatchesCarolSelector(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        (request[CarolClassOffset] != CarolWholeClass &&
            (request[CarolClassOffset] != CarolSubsetClass || !CarolSelectorCommands.Contains(request[CarolCommandOffset]))) ||
        response[CarolSelectorOffset] == request[CarolSelectorOffset];

    internal static bool IsStandardReport(ReadOnlySpan<byte> response) =>
        response.Length == Standard.Length && response[0] == Standard.ReportId;

    private static HidShortFeatureFrame.Variant VariantFor(ushort productId) =>
        ProductVariants.GetValueOrDefault(productId, Standard);

    private static Dictionary<byte, FeatureReplyDisposition> LoadStatuses()
    {
        var statuses = new Dictionary<byte, FeatureReplyDisposition>
        {
            [Status["success"].Byte()] = FeatureReplyDisposition.Success,
        };
        statuses.Add(Status["unsupported"].Byte(), FeatureReplyDisposition.Unsupported);
        foreach (var code in Status["readAgain"].Array(1, 256)) statuses.Add(code.Byte(), FeatureReplyDisposition.ReadAgain);
        foreach (var code in Status["sendAgain"].Array(1, 256)) statuses.Add(code.Byte(), FeatureReplyDisposition.SendAgain);
        return statuses;
    }
}
