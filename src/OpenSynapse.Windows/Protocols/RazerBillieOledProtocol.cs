namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Kraken V4 Pro (AudioBillieT1) class 0x17 OLED settings. This is the
/// OLEDSettings branch of the 64-byte report-id-2 sender: the payload length is at
/// byte 6, class 0x17 at byte 7, the command at byte 8 and the payload from byte 9.
/// It is intentionally separate from the 91-byte Control Pod dialect, whose
/// get/set command numbers are reversed for several settings.
/// </summary>
internal static class RazerBillieOledProtocol
{
    internal const byte ReportId = 0x02;
    internal const byte TransactionId = 0x60;
    internal const byte CommandClass = 0x17;
    internal const int ReportLength = 64;

    // AudioBillieT1Wired constants: Get/Set pairs are not symmetric.
    internal const byte GetBrightness = 0x83;
    internal const byte SetBrightness = 0x03;
    internal const byte GetTimeToHome = 0x84;
    internal const byte SetTimeToHome = 0x04;
    internal const byte GetLanguage = 0x85;
    internal const byte SetLanguage = 0x05;
    internal const byte GetTimeToDim = 0x86;
    internal const byte SetTimeToDim = 0x06;
    internal const byte GetHomeScreenActiveItem = 0x8D;
    internal const byte SetHomeScreenActiveItem = 0x0D;
    internal const byte GetScreensaver = 0x96;
    internal const byte SetScreensaver = 0x16;

    internal static byte[] CreateGet(byte command) => Create(command, []);

    internal static byte[] CreateSet(byte command, ReadOnlySpan<byte> payload) =>
        Create(command, payload);

    internal static bool TryRead(
        ReadOnlySpan<byte> report,
        byte expectedCommand,
        out byte status,
        out byte[] data)
    {
        status = 0;
        data = [];
        if (report.Length < ReportLength ||
            report[0] != ReportId ||
            report[2] != TransactionId ||
            report[7] != CommandClass ||
            report[8] != expectedCommand)
        {
            return false;
        }

        status = report[1];
        data = report[9..].ToArray();
        return true;
    }

    internal static byte ReadByte(ReadOnlySpan<byte> data) =>
        data.Length >= 1
            ? data[0]
            : throw new InvalidDataException("OLED response has no data byte.");

    internal static (byte Mode, byte Item) ReadPair(ReadOnlySpan<byte> data) =>
        data.Length >= 2
            ? (data[0], data[1])
            : throw new InvalidDataException("OLED response has fewer than two data bytes.");

    private static byte[] Create(byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ReportLength - 10)
        {
            throw new ArgumentException("OLED payload exceeds the 64-byte report.");
        }

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = TransactionId;
        report[6] = (byte)payload.Length;
        report[7] = CommandClass;
        report[8] = command;
        payload.CopyTo(report.AsSpan(9));
        return report;
    }
}
