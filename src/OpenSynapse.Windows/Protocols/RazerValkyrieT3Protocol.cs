using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// Local vendor source: bundles/056B/rzDevice25ValkyrieT3.6a7d2e9e843af8d2634a.js,
// _createDataSend / _getUSBTransferInResult. This is NOT the MXIC 50 41 envelope.
internal static class RazerValkyrieT3Protocol
{
    private static readonly PackJson Data = RazerMxicWire.Data["t3"].Object("frame", "variant", "success", "retry",
        "statusOffset", "transactionOffset", "transactionMax", "jolietMask", "getterMask", "sizes");
    private static readonly HidShortFeatureFrame Frame = new(Data["frame"], RazerFeatureReport.Length);
    private static readonly HidShortFeatureFrame.Variant Variant = Frame.ParseVariant(Data["variant"]);
    private static readonly int Status = Data["statusOffset"].Integer(1, RazerFeatureReport.DataSizeOffset - 1);
    private static readonly int Transaction = Data["transactionOffset"].Integer(1, Variant.Checksum.Start - 1);
    private static readonly byte Success = Data["success"].Byte(), GetterMask = Data["getterMask"].Byte();
    private static readonly HashSet<byte> Retry = Data["retry"].Array(1, 255).Select(x => x.Byte()).ToHashSet();
    private static readonly int Maximum = Data["transactionMax"].Integer(1, 255);
    internal static readonly byte JolietMask = Data["jolietMask"].Byte();
    internal static int ReportLength => Variant.Length;
    internal static byte ReportId => Variant.ReportId;
    private static int Capacity => ReportLength - RazerFeatureReport.ArgumentsOffset - 2;

    // T3 reuses protocol40 class/id pairs. Wire sizes differ for battery, DND and Joliet EQ.
    private static readonly PackJson Source = TrustedHidData.Load("razer-protocol40")["commands"];
    private static readonly PackJson Sizes = Data["sizes"].Object("battery", "dnd", "joliet-bands", "set-joliet-bands");
    private static readonly Dictionary<string, HidFeatureCommand> Commands = new()
    {
        ["battery"] = Command("battery", "battery"),
        ["eq-preset"] = Command("eq-preset"), ["set-eq-preset"] = Command("set-eq-preset"),
        ["eq-bands"] = Command("eq-bands"), ["set-eq-bands"] = Command("set-eq-bands"),
        ["joliet-bands"] = Command("eq-bands", "joliet-bands"),
        ["set-joliet-bands"] = Command("set-eq-bands", "set-joliet-bands"),
        ["mic-state"] = Command("mic-state"), ["set-mic-state"] = Command("set-mic-state"),
        ["dnd"] = Command("dnd", "dnd"), ["set-dnd"] = Command("set-dnd"),
        ["bass"] = RazerHeadsetAudioWire.Command("bass"), ["set-bass"] = RazerHeadsetAudioWire.Command("set-bass"),
    };

    static RazerValkyrieT3Protocol()
    {
        if (Status == Transaction || Retry.Contains(Success) || (Maximum & (Maximum + 1)) != 0 ||
            (JolietMask & Maximum) != 0 || Data["frame"]["payloadOffset"].Byte() != RazerFeatureReport.ArgumentsOffset ||
            Data["frame"]["sizeOffset"].Byte() != RazerFeatureReport.DataSizeOffset || Commands.Values.Any(x => x.Size > Capacity))
            throw Data.Error("invalid-short-frame");
    }

    private static HidFeatureCommand Command(string name, string? size = null)
    {
        var command = HidFeatureCommand.Parse(Source[name]);
        return size is null ? command : command with { Size = (byte)Sizes[size].Integer(1, Capacity) };
    }

    internal static byte[] Tuple(string operation)
    {
        var command = Commands[operation];
        return [command.Size, command.Class, command.Id];
    }

    internal static byte[] Create(string operation, ReadOnlySpan<byte> payload) => Encode(Commands[operation], payload);

    // Also used by the Mako X lighting and power channels, whose sizes are variable.
    internal static byte[] Create(byte commandClass, byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > Capacity) throw new ArgumentOutOfRangeException(nameof(payload));
        return Encode(new((byte)payload.Length, commandClass, command), payload);
    }

    private static byte[] Encode(HidFeatureCommand command, ReadOnlySpan<byte> payload) =>
        Frame.Encode(Variant, RazerFeatureReport.CreateRequest(1, command, payload));

    internal static byte[] NextRequest(byte[] report, byte mask, ref byte transaction)
    {
        if (report.Length != ReportLength || report[0] != ReportId)
            throw new ArgumentException("A Valkyrie T3 feature64/report7 request is required.", nameof(report));
        var request = report.ToArray();
        // The transaction rotates outside the XOR range and skips zero on wrap.
        transaction = (byte)(transaction % Maximum + 1);
        request[Transaction] = (byte)((mask & ~Maximum) | transaction);
        return request;
    }

    internal static bool IsRead(ReadOnlySpan<byte> request) => (request[RazerFeatureReport.CommandIdOffset] & GetterMask) != 0;
    internal static bool ShouldRetry(ReadOnlySpan<byte> reply) => Retry.Contains(reply[Status]);
    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply) =>
        reply.Length == ReportLength && reply[0] == ReportId && Frame.Matches(request, reply);

    internal static byte[] ReadPayload(ReadOnlySpan<byte> reply)
    {
        if (!Frame.TryReadPayload(reply, out var payload))
            throw new InvalidDataException("Invalid Valkyrie T3 feature report length.");
        if (reply[Status] != Success)
            throw new InvalidOperationException($"Valkyrie T3 command failed: status 0x{reply[Status]:X2}.");
        return payload.ToArray();
    }
}
