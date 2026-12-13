using System.Text;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// AudioKrakenBase / OdessaT2 37-byte HID report channel. The bundle sends a fixed
/// 37-byte report through hid.write/hid.read; the first bytes identify the command and
/// responses use the same frame. This is not the 91-byte feature-report family.
/// </summary>
internal static class RazerKrakenBaseProtocol
{
    internal const int ReportLength = 37;
    internal const byte HapticsTransaction = 0x60;
    internal const byte GetHapticsCommand = 0x8B;
    internal const byte SetHapticsCommand = 0x8A;
    internal const byte HapticsResponsePrefix = 0x61;
    internal const byte HapticsMinimumIntensity = 0;
    internal const byte HapticsMaximumIntensity = 6;

    internal static byte[] CreateFirmwareRequest() => Frame(4, 32, 2, 0, 48);
    internal static byte[] CreateHapticsControlRequest() =>
        ChecksummedFrame(HapticsTransaction, GetHapticsCommand);

    internal static byte[] CreateSetHapticsControlRequest(bool enabled, byte intensity)
    {
        if (intensity is < HapticsMinimumIntensity or > HapticsMaximumIntensity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intensity),
                intensity,
                $"KrakenBase haptics intensity is {HapticsMinimumIntensity}..{HapticsMaximumIntensity}.");
        }

        return ChecksummedFrame(
            HapticsTransaction,
            SetHapticsCommand,
            0x01,
            enabled ? (byte)0x01 : (byte)0x00,
            intensity);
    }

    internal static RazerHapticsControlState ParseHapticsControl(ReadOnlySpan<byte> response)
    {
        // getHapticsControl() reads data[4] as enabled and data[5] as intensity
        // after the 0x61/0x8B response prefix. The setter echoes 0x61/0x8A, so
        // only the getter parser validates the read command.
        if (response.Length < 6 ||
            response[0] != HapticsResponsePrefix ||
            response[1] != GetHapticsCommand)
        {
            throw new InvalidDataException("KrakenBase returned an invalid haptics control response.");
        }

        // getHapticsControl() treats only 1 as enabled; any other byte is off.
        var enabled = response[4] == 1;
        var intensity = response[5];
        if (intensity > HapticsMaximumIntensity)
        {
            throw new InvalidDataException(
                $"KrakenBase returned an invalid haptics intensity {intensity}.");
        }

        return new RazerHapticsControlState(enabled, intensity);
    }
    internal static byte[] CreateSerialNumberRequest(ushort productId = 0) =>
        productId == 0x0520 ? Frame(4, 32, 22, 0x3F, 0xB0) : Frame(4, 32, 22, 127, 0);
    internal static byte[] CreateHardwareIdRequest() => Frame(4, 32, 1, 127, 33);

    // The bundle writes 37 bytes through a USB control transfer; the HID collection
    // reports a longer fixed output report, and WriteFile rejects a short buffer.
    internal static byte[] PadOutputReport(byte[] request, int outputReportLength)
    {
        if (outputReportLength <= request.Length) return request;
        var padded = new byte[outputReportLength];
        request.CopyTo(padded, 0);
        return padded;
    }

    internal static Version? ParseFirmware(ReadOnlySpan<byte> response, ushort productId = 0)
    {
        if (response.Length < 3) return null;
        if (productId is 0x0520 or 0x0526 or 0x0527 or 0x0529)
            return new Version(response[2], response[1], 0, 0);
        return new Version(
            (response[2] >> 4) & 0xF,
            response[2] & 0xF,
            (response[1] >> 4) & 0xF,
            response[1] & 0xF);
    }

    internal static string? ParseSerialNumber(ReadOnlySpan<byte> response)
    {
        if (response.Length < 23) return null;
        var builder = new StringBuilder(22);
        for (var index = 1; index < 23; index++)
        {
            var value = response[index];
            if (value is >= 32 and < 127) builder.Append((char)value);
        }
        return builder.Length == 0 ? null : builder.ToString();
    }

    internal static byte? ParseHardwareId(ReadOnlySpan<byte> response) =>
        response.Length > 1 ? response[1] : null;

    private static byte[] Frame(params byte[] head)
    {
        var report = new byte[ReportLength];
        head.CopyTo(report, 0);
        return report;
    }

    private static byte[] ChecksummedFrame(params byte[] head)
    {
        var report = Frame(head);
        var sum = 0;
        for (var index = 1; index < ReportLength - 1; index++)
        {
            sum += report[index];
        }

        report[^1] = unchecked((byte)(256 - sum));
        return report;
    }
}
