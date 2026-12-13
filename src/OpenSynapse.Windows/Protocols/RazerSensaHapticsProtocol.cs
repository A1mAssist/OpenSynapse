namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Kraken V4 X Sensa HD (059F) uses a dedicated 64-byte Sensa endpoint on interface 4.
/// The frames come from rzDevice40BillieT3H: report id 2, input report id 1, mode
/// get/set 0x87/0x07 and gain set 0x08 with 16-bit little-endian body/gain fields.
/// </summary>
public static class RazerSensaHapticsProtocol
{
    public const ushort ProductId = 0x059F;
    public const byte OutputReportId = 2;
    public const byte InputReportId = 1;
    public const int ReportLength = 64;

    public const byte Control = 0;
    public const byte SetModeCommand = 0x07;
    public const byte GetModeCommand = 0x87;
    public const byte SetGainCommand = 0x08;
    public const byte StreamCommand = 0x0E;

    public const ushort AllBodyParts = 0;
    public const ushort MinGain = 0;
    public const ushort MaxGain = 100;

    public const int MaxStreamFrameLength = 59;

    public static byte[] CreateGetMode(byte transactionId) =>
        Frame([OutputReportId, 4, Control, transactionId, GetModeCommand]);

    public static byte[] CreateSetMode(byte transactionId, byte mode) =>
        Frame([OutputReportId, 5, Control, transactionId, SetModeCommand, mode]);

    public static byte[] CreateSetGain(
        byte transactionId,
        byte mode,
        ushort bodyPart,
        ushort gain) =>
        Frame(
        [
            OutputReportId,
            9,
            Control,
            transactionId,
            SetGainCommand,
            mode,
            (byte)bodyPart,
            (byte)(bodyPart >> 8),
            (byte)gain,
            (byte)(gain >> 8),
        ]);

    public static byte[] CreateStream(byte transactionId, ReadOnlySpan<byte> frame)
    {
        if (frame.Length > MaxStreamFrameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frame), frame.Length, $"Sensa stream frames are at most {MaxStreamFrameLength} bytes.");
        }

        var report = new byte[ReportLength];
        report[0] = OutputReportId;
        report[1] = checked((byte)(4 + frame.Length));
        report[2] = Control;
        report[3] = transactionId;
        report[4] = StreamCommand;
        frame.CopyTo(report.AsSpan(5));
        return report;
    }

    public static bool IsModeResponse(ReadOnlySpan<byte> response, byte transactionId, byte commandId) =>
        response.Length >= 6 &&
        response[0] == InputReportId &&
        response[1] == 5 &&
        response[2] == Control &&
        response[3] == transactionId &&
        response[4] == commandId;

    public static bool IsGainResponse(ReadOnlySpan<byte> response, byte transactionId) =>
        response.Length >= 10 &&
        response[0] == InputReportId &&
        response[1] == 9 &&
        response[2] == Control &&
        response[3] == transactionId &&
        response[4] == SetGainCommand;

    public static byte ReadMode(ReadOnlySpan<byte> response)
    {
        if (response.Length < 6 || !IsModeResponse(response, response[3], GetModeCommand))
        {
            throw new InvalidDataException("Sensa mode response is malformed.");
        }

        return response[5];
    }

    public static (byte Mode, ushort BodyPart, ushort Gain) ReadGain(ReadOnlySpan<byte> response)
    {
        if (response.Length < 10 || !IsGainResponse(response, response[3]))
        {
            throw new InvalidDataException("Sensa gain response is malformed.");
        }

        return (
            response[5],
            (ushort)(response[6] | (response[7] << 8)),
            (ushort)(response[8] | (response[9] << 8)));
    }

    private static byte[] Frame(ReadOnlySpan<byte> command)
    {
        var report = new byte[ReportLength];
        command.CopyTo(report);
        return report;
    }
}
