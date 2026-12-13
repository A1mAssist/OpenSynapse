namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Kraken V4 Pro (AudioBillieT1) haptics branch of the 64-byte report-id-2 sender.
/// The frame carries class 0x16 / command 0x5F at bytes 7/8, a 36-byte payload from
/// byte 10, and a byte-sum checksum at byte 45.
/// </summary>
internal static class RazerBillieHapticsProtocol
{
    internal const byte ReportId = 0x02;
    internal const byte TransactionId = 0x60;
    internal const byte HapticsClass = 0x16;
    internal const byte HapticsCommand = 0x5F;
    internal const int ReportLength = 64;
    internal const int PayloadLength = 36;

    internal static readonly byte[] GetIntensityCommand = [0x8B, 0x00];
    internal static readonly byte[] SetIntensityCommand = [0x8A, 0x01];

    internal static byte[] CreateGetIntensity(bool dongle) =>
        Create(GetIntensityCommand, [], dongle);

    internal static byte[] CreateSetIntensity(bool enabled, byte value, bool dongle) =>
        Create(SetIntensityCommand, [enabled ? (byte)1 : (byte)0, value], dongle);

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
            report[10] != expectedCommand)
        {
            return false;
        }

        status = report[1];
        data = report.Slice(10, PayloadLength - 10).ToArray();
        return true;
    }

    internal static RazerHapticsControlState ReadIntensity(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5)
        {
            throw new InvalidDataException("Haptics intensity response is truncated.");
        }

        return new RazerHapticsControlState(data[3] == 1, data[4]);
    }

    private static byte[] Create(
        ReadOnlySpan<byte> command,
        ReadOnlySpan<byte> payload,
        bool dongle)
    {
        if (command.Length + payload.Length > PayloadLength - 1)
        {
            throw new ArgumentException("Haptics command and payload exceed the report.");
        }

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = TransactionId;
        report[6] = (byte)(PayloadLength + 1);
        report[7] = HapticsClass;
        report[8] = HapticsCommand;
        report[9] = dongle ? (byte)0x80 : (byte)0x00;
        command.CopyTo(report.AsSpan(10));
        payload.CopyTo(report.AsSpan(10 + command.Length));

        byte sum = 0;
        // The bundle checksums report[10..35] and stores the result at report[45].
        for (var index = 10; index < PayloadLength; index++)
        {
            sum += report[index];
        }

        report[10 + PayloadLength - 1] = unchecked((byte)(0x100 - sum));
        return report;
    }
}
