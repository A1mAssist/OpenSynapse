using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Kraken V4 Pro (AudioBillieT1) haptics on the report-id-2 sender.</summary>
internal static class RazerBillieHapticsProtocol
{
    private static readonly PackJson Spec = RazerHapticsProtocol.Definition["billie"].Object(
        "template", "statusOffset", "transactionOffset", "directionOffset", "dongle", "payloadOffset",
        "checksumOffset", "sumEndExclusive", "get", "set", "replyLength", "ackOffset", "ack", "enableOffset", "intensityOffset");
    private static readonly HidReportRequest Template = HidReportRequest.Parse(Spec["template"], 64, null, null);
    private static readonly byte[] Header = Template.Encode();
    private static readonly int Status = Spec["statusOffset"].Integer(1, Template.Length - 1);
    private static readonly int Transaction = Spec["transactionOffset"].Integer(Status + 1, Template.Length - 1);
    private static readonly int Direction = Spec["directionOffset"].Integer(Transaction + 1, Template.Length - 1);
    private static readonly byte Dongle = Spec["dongle"].Byte();
    private static readonly int Payload = Spec["payloadOffset"].Integer(Direction + 1, Template.Length - 5);
    private static readonly int Checksum = Spec["checksumOffset"].Integer(Payload + 4, Template.Length - 1);
    // The bundle sums report[10..36), not the entire region before the checksum at 45.
    private static readonly HidReportChecksum Sum = new(false, Payload, Spec["sumEndExclusive"].Integer(Payload + 4, Checksum));
    private static readonly int ReplyLength = Spec["replyLength"].Integer(5, Checksum - Payload);
    private static readonly int AckOffset = Spec["ackOffset"].Integer(1, ReplyLength - 3);
    private static readonly byte Ack = Spec["ack"].Byte();
    private static readonly int Enable = Spec["enableOffset"].Integer(AckOffset + 1, ReplyLength - 2);
    private static readonly int Intensity = Spec["intensityOffset"].Integer(Enable + 1, ReplyLength - 1);
    private static readonly byte[] Get = Spec["get"].Array(2, 2).Select(value => value.Byte()).ToArray();
    private static readonly byte[] Set = Spec["set"].Array(2, 2).Select(value => value.Byte()).ToArray();
    internal static ReadOnlySpan<byte> GetIntensityCommand => Get;
    internal static ReadOnlySpan<byte> SetIntensityCommand => Set;

    internal static byte[] CreateGetIntensity(bool dongle) => Create(Get, [], dongle);

    internal static byte[] CreateSetIntensity(bool enabled, byte value, bool dongle) =>
        Create(Set, [enabled ? (byte)1 : (byte)0, value], dongle);

    internal static bool TryRead(ReadOnlySpan<byte> report, byte expectedCommand, out byte status, out byte[] data)
    {
        status = 0;
        data = [];
        if (report.Length < Template.Length || report[0] != Header[0] ||
            report[Transaction] != Header[Transaction] || report[Payload] != expectedCommand)
            return false;

        status = report[Status];
        data = report.Slice(Payload, ReplyLength).ToArray();
        return true;
    }

    internal static bool IsAcknowledged(ReadOnlySpan<byte> data) => data.Length > AckOffset && data[AckOffset] == Ack;

    internal static RazerHapticsControlState ReadIntensity(ReadOnlySpan<byte> data)
    {
        if (data.Length <= Intensity)
            throw new InvalidDataException("Haptics intensity response is truncated.");
        return new(data[Enable] == 1, data[Intensity]);
    }

    private static byte[] Create(ReadOnlySpan<byte> command, ReadOnlySpan<byte> payload, bool dongle)
    {
        var report = Template.Encode();
        if (dongle) report[Direction] = Dongle;
        command.CopyTo(report.AsSpan(Payload));
        payload.CopyTo(report.AsSpan(Payload + command.Length));
        report[Checksum] = unchecked((byte)-Sum.Calculate(report));
        return report;
    }
}
