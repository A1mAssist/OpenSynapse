using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Kraken V4 X Sensa HD (059F), dedicated duplex endpoint on interface 4.</summary>
public static class RazerSensaHapticsProtocol
{
    public const ushort ProductId = 0x059F;
    public const ushort AllBodyParts = 0;
    public const ushort MinGain = 0;
    public const ushort MaxGain = 100;

    private static readonly PackJson Spec = RazerHapticsProtocol.Definition["sensa"].Object(
        "length", "inputId", "outputId", "control", "sizeOffset", "controlOffset", "transactionOffset",
        "commandOffset", "modeOffset", "bodyLE", "gainLE", "getMode", "setMode", "setGain", "stream", "transactions");
    public static int ReportLength { get; } = Spec["length"].Integer(10, 64);
    public static byte OutputReportId { get; } = Spec["outputId"].Byte();
    public static byte InputReportId { get; } = Spec["inputId"].Byte();
    public static byte Control { get; } = Spec["control"].Byte();
    public static byte SetModeCommand { get; } = Spec["setMode"].Byte();
    public static byte GetModeCommand { get; } = Spec["getMode"].Byte();
    public static byte SetGainCommand { get; } = Spec["setGain"].Byte();
    public static byte StreamCommand { get; } = Spec["stream"].Byte();
    private static readonly int Size = Spec["sizeOffset"].Integer(1, ReportLength - 9);
    private static readonly int ControlOffset = Spec["controlOffset"].Integer(Size + 1, ReportLength - 8);
    private static readonly int Tx = Spec["transactionOffset"].Integer(ControlOffset + 1, ReportLength - 7);
    private static readonly int Command = Spec["commandOffset"].Integer(Tx + 1, ReportLength - 6);
    private static readonly int Mode = Spec["modeOffset"].Integer(Command + 1, ReportLength - 5);
    private static readonly int Body = Spec["bodyLE"].Integer(Mode + 1, ReportLength - 4);
    private static readonly int Gain = Spec["gainLE"].Integer(Body + 2, ReportLength - 2);
    private static readonly PackJson[] Range = Spec["transactions"].Array(2, 2);
    private static readonly byte First = (byte)Range[0].Integer(1, byte.MaxValue);
    private static readonly byte Last = (byte)Range[1].Integer(First, byte.MaxValue);
    public static int MaxStreamFrameLength => ReportLength - Mode;
    internal static byte NextTransaction(byte current) => current < First || current >= Last ? First : (byte)(current + 1);

    public static byte[] CreateGetMode(byte transactionId) => Frame(transactionId, GetModeCommand, Command + 1);

    public static byte[] CreateSetMode(byte transactionId, byte mode)
    {
        var report = Frame(transactionId, SetModeCommand, Mode + 1);
        report[Mode] = mode;
        return report;
    }

    public static byte[] CreateSetGain(byte transactionId, byte mode, ushort bodyPart, ushort gain)
    {
        var report = Frame(transactionId, SetGainCommand, Gain + 2);
        report[Mode] = mode;
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(Body), bodyPart);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(Gain), gain);
        return report;
    }

    public static byte[] CreateStream(byte transactionId, ReadOnlySpan<byte> frame)
    {
        if (frame.Length > MaxStreamFrameLength)
            throw new ArgumentOutOfRangeException(nameof(frame), frame.Length,
                $"Sensa stream frames are at most {MaxStreamFrameLength} bytes.");
        var report = Frame(transactionId, StreamCommand, Mode + frame.Length);
        frame.CopyTo(report.AsSpan(Mode));
        return report;
    }

    public static bool IsModeResponse(ReadOnlySpan<byte> response, byte transactionId, byte commandId) =>
        Matches(response, transactionId, commandId, Mode + 1);

    internal static bool MatchesSetMode(ReadOnlySpan<byte> response, byte transactionId, byte mode) =>
        IsModeResponse(response, transactionId, SetModeCommand) && response[Mode] == mode;

    public static bool IsGainResponse(ReadOnlySpan<byte> response, byte transactionId) =>
        Matches(response, transactionId, SetGainCommand, Gain + 2);

    public static byte ReadMode(ReadOnlySpan<byte> response)
    {
        if (response.Length <= Tx || !IsModeResponse(response, response[Tx], GetModeCommand))
            throw new InvalidDataException("Sensa mode response is malformed.");
        return response[Mode];
    }

    public static (byte Mode, ushort BodyPart, ushort Gain) ReadGain(ReadOnlySpan<byte> response)
    {
        if (response.Length <= Tx || !IsGainResponse(response, response[Tx]))
            throw new InvalidDataException("Sensa gain response is malformed.");
        return (response[Mode], BinaryPrimitives.ReadUInt16LittleEndian(response[Body..]),
            BinaryPrimitives.ReadUInt16LittleEndian(response[Gain..]));
    }

    // The length field omits the HID report ID, but includes the length byte itself.
    private static byte[] Frame(byte transactionId, byte command, int used)
    {
        var report = new byte[ReportLength];
        report[0] = OutputReportId;
        report[Size] = checked((byte)(used - 1));
        report[ControlOffset] = Control;
        report[Tx] = transactionId;
        report[Command] = command;
        return report;
    }

    private static bool Matches(ReadOnlySpan<byte> response, byte transactionId, byte command, int used) =>
        response.Length >= used && response[0] == InputReportId && response[Size] == used - 1 &&
        response[ControlOffset] == Control && response[Tx] == transactionId && response[Command] == command;
}
