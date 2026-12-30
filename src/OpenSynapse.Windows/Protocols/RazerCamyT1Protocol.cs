using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Seiren V2 Pro/X (0542/0543) microphone commands. AudioCamyT1/T2 talk to the
/// device through an eight-byte HID report: F0 | read flag | command | value |
/// 00 00 00 | checksum. The checksum is the two's complement of the low byte of
/// bytes 0..6. Every byte below was read from RzNative_0542 1.0.25.0
/// (SetMic_HPF, GetMic_HPF, SetMic_Limiter, GetMic_Limiter, SetMic_Mute,
/// GetMic_Mute, SetMic_Volume, GetMic_Volume).
/// </summary>
public static class RazerCamyT1Protocol
{
    public const int ReportLength = 8;
    private static readonly PackJson Layout = TrustedHidData.Load("razer-camyt1").Object("timeoutMs", "attempts", "pollMs", "command",
        "flagOffset", "readFlag", "writeFlag", "valueOffset", "negativeSum", "microphone");
    private static readonly HidReportRequest Command = HidReportRequest.Parse(Layout["command"], ReportLength, null, "u8");
    public static byte ReportId { get; } = Command.Encode()[0];
    internal static TimeSpan Timeout { get; } = TimeSpan.FromMilliseconds(Layout["timeoutMs"].Integer(1, 5000));
    internal static int Attempts { get; } = Layout["attempts"].Integer(1, 10);
    internal static TimeSpan PollDelay { get; } = TimeSpan.FromMilliseconds(Layout["pollMs"].Integer(1, 100));
    private static readonly PackJson NegativeSum = Layout["negativeSum"].Object("start", "offset");
    private static readonly int SumOffset = NegativeSum["offset"].Integer(4, ReportLength - 1);
    private static readonly HidReportChecksum Sum = new(false, NegativeSum["start"].Integer(0, SumOffset - 1), SumOffset);
    internal static int CommandOffset { get; } = Layout["command"]["input"]["offset"].Integer(1, SumOffset - 1);
    private static readonly int FlagOffset = Layout["flagOffset"].Integer(1, SumOffset - 1),
        ValueOffset = Layout["valueOffset"].Integer(1, SumOffset - 1);
    public static byte ReadFlag { get; } = Layout["readFlag"].Byte();
    private static readonly byte WriteFlag = Layout["writeFlag"].Byte();
    private static readonly PackJson Mic = Layout["microphone"].Object("volume", "mute", "highPassFilter", "limiter");
    public static byte MicVolume { get; } = Mic["volume"].Byte();
    public static byte MicMute { get; } = Mic["mute"].Byte();
    public static byte MicHighPassFilter { get; } = Mic["highPassFilter"].Byte();
    public static byte MicLimiter { get; } = Mic["limiter"].Byte();

    static RazerCamyT1Protocol()
    {
        if (Command.Length != ReportLength || ReadFlag == WriteFlag ||
            new[] { FlagOffset, CommandOffset, ValueOffset }.Distinct().Count() != 3 ||
            new[] { MicVolume, MicMute, MicHighPassFilter, MicLimiter }.Distinct().Count() != 4)
            throw Layout.Error("invalid-camyt1-layout");
    }

    public static byte[] CreateReadRequest(byte command) => Create(command, 0, read: true);

    public static byte[] CreateWriteRequest(byte command, byte value) =>
        Create(command, value, read: false);

    public static byte ParseValue(ReadOnlySpan<byte> response, byte expectedCommand)
    {
        if (response.Length < ReportLength)
        {
            throw new InvalidDataException(
                $"CamyT1 response must be {ReportLength} bytes, got {response.Length}.");
        }

        if (response[0] != ReportId || response[CommandOffset] != expectedCommand)
        {
            throw new InvalidDataException(
                $"CamyT1 response header {response[0]:X2}:{response[CommandOffset]:X2} does not match " +
                $"{ReportId:X2}:{expectedCommand:X2}.");
        }

        return response[ValueOffset];
    }

    private static byte[] Create(byte command, byte value, bool read)
    {
        var report = Command.Encode(value: command);
        report[FlagOffset] = read ? ReadFlag : WriteFlag;
        report[ValueOffset] = value;
        report[SumOffset] = unchecked((byte)-Sum.Calculate(report));
        return report;
    }
}
