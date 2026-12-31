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
    private static readonly PackJson Layout = TrustedHidData.Load("razer-camyt1").Object("control", "microphone");
    private static readonly HidByteControl Control = new(Layout["control"], ReportLength);
    internal static HidOutputPlan Transport => Control.Plan;
    internal static int CommandOffset => Control.CommandOffset;
    public static byte ReportId => Control.ReportId;
    public static byte ReadFlag => Control.ReadFlag;
    private static readonly PackJson Mic = Layout["microphone"].Object("volume", "mute", "highPassFilter", "limiter");
    public static byte MicVolume { get; } = Mic["volume"].Byte();
    public static byte MicMute { get; } = Mic["mute"].Byte();
    public static byte MicHighPassFilter { get; } = Mic["highPassFilter"].Byte();
    public static byte MicLimiter { get; } = Mic["limiter"].Byte();

    static RazerCamyT1Protocol()
    {
        if (new[] { MicVolume, MicMute, MicHighPassFilter, MicLimiter }.Distinct().Count() != 4)
            throw Layout.Error("invalid-camyt1-layout");
    }

    public static byte[] CreateReadRequest(byte command) => Control.Create(command, 0, read: true);

    public static byte[] CreateWriteRequest(byte command, byte value) =>
        Control.Create(command, value, read: false);

    public static byte ParseValue(ReadOnlySpan<byte> response, byte expectedCommand) =>
        Control.ParseValue(response, expectedCommand);
}
