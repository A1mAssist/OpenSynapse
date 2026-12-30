using OpenSynapse.Core.DevicePacks;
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
    internal const byte HapticsMinimumIntensity = 0;
    internal const byte HapticsMaximumIntensity = 6;
    private static readonly PackJson Layout = RazerKrakenWire.Data["base"].Object("length", "firmware", "serial", "serial0520", "hardwareId",
        "firmwareBytes", "version", "serialStart", "serialLength", "hardware", "haptics");
    private static readonly int Length = Layout["length"].Integer(ReportLength, ReportLength), Hardware = Layout["hardware"].Integer(0, Length - 1),
        SerialStart = Layout["serialStart"].Integer(0, Length - 1), SerialLength = Layout["serialLength"].Integer(1, Length - SerialStart);
    private static readonly int[] VersionFields = Layout["version"].Array(2, 2).Select(field => field.Integer(0, Length - 1)).ToArray();
    private static readonly HashSet<ushort> FirmwareBytes = RazerKrakenWire.Products(Layout["firmwareBytes"]);
    private static readonly HidReportRequest Firmware = Request("firmware"), Serial = Request("serial"),
        Serial0520 = Request("serial0520"), HardwareId = Request("hardwareId");
    private static readonly PackJson Haptics = Layout["haptics"].Object("read", "write", "enabled", "intensity", "sumStart", "sumEnd",
        "successPrefix", "replyEnabled", "replyIntensity", "attempts");
    private static readonly byte[] Read = RazerKrakenWire.Bytes(Haptics["read"], 2, 2), Write = RazerKrakenWire.Bytes(Haptics["write"], 3, 3);
    private static readonly int SumEnd = Haptics["sumEnd"].Integer(5, Length - 1), Enabled = Haptics["enabled"].Integer(Write.Length, SumEnd - 1),
        Intensity = Haptics["intensity"].Integer(Write.Length, SumEnd - 1), ReplyEnabled = Haptics["replyEnabled"].Integer(2, Length - 1),
        ReplyIntensity = Haptics["replyIntensity"].Integer(2, Length - 1);
    private static readonly HidReportChecksum Sum = new(false, Haptics["sumStart"].Integer(0, SumEnd - 1), SumEnd);
    internal static readonly int Attempts = Haptics["attempts"].Integer(1, 5);
    internal static byte HapticsTransaction => Read[0];
    internal static byte GetHapticsCommand => Read[1];
    internal static byte SetHapticsCommand => Write[1];
    internal static readonly byte HapticsResponsePrefix = Haptics["successPrefix"].Byte();

    static RazerKrakenBaseProtocol()
    {
        if (Enabled == Intensity || ReplyEnabled == ReplyIntensity || Read[0] != Write[0] || Read[1] == Write[1] ||
            VersionFields[0] == VersionFields[1]) throw Layout.Error("invalid-kraken-base-layout");
    }

    private static HidReportRequest Request(string key)
    {
        var request = HidReportRequest.Parse(Layout[key], Length, null, null);
        return request.Length == Length ? request : throw Layout[key].Error("invalid-kraken-base-length");
    }

    internal static byte[] CreateFirmwareRequest() => Firmware.Encode();
    internal static byte[] CreateHapticsControlRequest() => ChecksummedFrame(RazerKrakenWire.Frame(Length, Read));

    internal static byte[] CreateSetHapticsControlRequest(bool enabled, byte intensity)
    {
        if (intensity is < HapticsMinimumIntensity or > HapticsMaximumIntensity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intensity),
                intensity,
                $"KrakenBase haptics intensity is {HapticsMinimumIntensity}..{HapticsMaximumIntensity}.");
        }

        var report = RazerKrakenWire.Frame(Length, Write);
        report[Enabled] = enabled ? (byte)1 : (byte)0;
        report[Intensity] = intensity;
        return ChecksummedFrame(report);
    }

    internal static bool MatchesHaptics(ReadOnlySpan<byte> response, byte command) =>
        response.Length >= Read.Length && response[0] == HapticsResponsePrefix && response[1] == command;

    internal static RazerHapticsControlState ParseHapticsControl(ReadOnlySpan<byte> response)
    {
        if (response.Length <= Math.Max(ReplyEnabled, ReplyIntensity) || !MatchesHaptics(response, GetHapticsCommand))
            throw new InvalidDataException("KrakenBase returned an invalid haptics control response.");
        var enabled = response[ReplyEnabled] == 1;
        var intensity = response[ReplyIntensity];
        if (intensity > HapticsMaximumIntensity)
        {
            throw new InvalidDataException(
                $"KrakenBase returned an invalid haptics intensity {intensity}.");
        }

        return new RazerHapticsControlState(enabled, intensity);
    }

    internal static byte[] CreateSerialNumberRequest(ushort productId = 0) => (productId == 0x0520 ? Serial0520 : Serial).Encode();
    internal static byte[] CreateHardwareIdRequest() => HardwareId.Encode();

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
        if (response.Length <= Math.Max(VersionFields[0], VersionFields[1])) return null;
        if (FirmwareBytes.Contains(productId))
            return new Version(response[VersionFields[0]], response[VersionFields[1]], 0, 0);
        return new Version(
            (response[VersionFields[0]] >> 4) & 0xF,
            response[VersionFields[0]] & 0xF,
            (response[VersionFields[1]] >> 4) & 0xF,
            response[VersionFields[1]] & 0xF);
    }

    internal static string? ParseSerialNumber(ReadOnlySpan<byte> response)
    {
        if (response.Length < SerialStart + SerialLength) return null;
        var builder = new StringBuilder(SerialLength);
        for (var index = SerialStart; index < SerialStart + SerialLength; index++)
        {
            var value = response[index];
            if (value is >= 32 and < 127) builder.Append((char)value);
        }
        return builder.Length == 0 ? null : builder.ToString();
    }

    internal static byte? ParseHardwareId(ReadOnlySpan<byte> response) =>
        response.Length > Hardware ? response[Hardware] : null;

    private static byte[] ChecksummedFrame(byte[] report)
    {
        report[SumEnd] = unchecked((byte)-Sum.Calculate(report));
        return report;
    }
}
