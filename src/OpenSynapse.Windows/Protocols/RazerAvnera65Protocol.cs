using System.Buffers.Binary;
using Wire = OpenSynapse.Windows.Protocols.RazerAvnera65Wire;
using static OpenSynapse.Windows.Protocols.RazerAvnera65Wire;
using System.Text;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// AudioAvnera's report channel (report id 255). The JS bundle writes a 64-byte
/// output report with the FF 0A transport header and reads a 65-byte feature
/// response with the same header. This is not the protocol-25 91-byte
/// class/command envelope.
/// </summary>
internal static class RazerAvnera65Protocol
{
    internal const int WriteLength = 64;
    internal const int ReadLength = 65;
    internal static byte ReportId => Wire.ReportId;
    internal static byte Sync => Wire.Sync;
    internal static byte ResponseSync => Wire.ResponseSync;

    internal static byte[] FirmwareHeader => Wire.Header("Firmware");
    internal static byte[] SerialHeader => Wire.Header("Serial");
    internal static byte[] EditionHeader => Wire.Header("Edition");
    internal static byte[] DockFirmwareHeader => Wire.Header("DockFirmware");
    internal static byte[] DockSerialHeader => Wire.Header("DockSerial");
    internal static byte[] DockEditionHeader => Wire.Header("DockEdition");
    internal static byte[] LinkStatusHeader => Wire.Header("LinkStatus");
    internal static byte[] BatteryHeader => Wire.Header("Battery");
    internal static byte[] SidetoneHeader => Wire.Header("Sidetone");
    internal static byte[] SilenceDetectionHeader => Wire.Header("SilenceDetection");
    internal static byte[] HapticsHeader => Wire.Header("Haptics");
    internal static byte[] ChromaEffectHeader => Wire.Header("ChromaEffect");
    internal static byte[] ChromaBrightnessHeader => Wire.Header("ChromaBrightness");

    internal static byte[] CreateFirmwareRequest() => Wire.Request("Firmware");
    internal static byte[][] CreateSerialRequests() => Wire.Sequence("Serial");
    internal static byte[][] CreateEditionRequests() => Wire.Sequence("Edition");
    internal static byte[] CreateDockFirmwareRequest() => Wire.Request("DockFirmware");
    internal static byte[][] CreateDockSerialRequests() => Wire.Sequence("DockSerial");
    internal static byte[][] CreateDockEditionRequests() => Wire.Sequence("DockEdition");
    internal static byte[] CreateLinkStatusRequest() => Wire.Request("LinkStatus");
    internal static byte[] CreateBatteryRequest() => Wire.Request("Battery");
    internal static byte[] CreateSidetoneRequest() => Wire.Request("Sidetone");
    internal static byte[] CreateSilenceDetectionRequest() => Wire.Request("SilenceDetection");
    internal static byte[] CreateHapticsRequest() => Wire.Request("Haptics");
    internal static byte[] CreateChromaEffectRequest() => Wire.Request("ChromaEffect");
    internal static byte[] CreateChromaBrightnessRequest() => Wire.Request("ChromaBrightness");

    internal static byte[] CreateSetSidetoneRequest(byte percent, ushort productId = 0)
    {
        if (percent > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        return Wire.Request("SetSidetone", [checked((byte)(Zero + percent * Wire.Range(productId) / 100))]);
    }

    internal static byte[] CreateSetSilenceDetectionRequest(bool enabled, ushort period) =>
        Wire.WithWord("SetSilenceDetection", enabled, period);

    // Old imported profiles may carry a raw word, but the haptics value is a percentage.
    internal static byte[] CreateSetHapticsRequest(bool enabled, ushort strength) =>
        Wire.WithWord("SetHaptics", enabled, Math.Min(strength, (ushort)100));

    internal static byte[] CreateSetChromaEffectRequest(RazerChromaEffect effect, byte red, byte green, byte blue)
    {
        Span<byte> payload = stackalloc byte[ColorLength];
        payload.Clear();
        payload[Effect] = (byte)effect;
        if (effect == RazerChromaEffect.Static)
        {
            payload[Rgb] = red;
            payload[Rgb + 1] = green;
            payload[Rgb + 2] = blue;
        }
        return Wire.Request("SetChromaEffect", payload);
    }

    internal static byte[] CreateSetChromaBrightnessRequest(byte percent) =>
        Wire.Request("SetChromaBrightness", [(byte)Math.Clamp(255 * percent / 100, 0, 255)]);

    internal static byte[] CreateSetChromaFrameRequest(byte red, byte green, byte blue) =>
        Wire.Request("SetChromaFrame", [red, green, blue]);

    internal static bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> header) => Wire.Matches(response, header);

    internal static Version ReadFirmware(ReadOnlySpan<byte> response) =>
        ReadFirmware(response, FirmwareHeader);

    internal static Version ReadFirmware(ReadOnlySpan<byte> response, ushort productId)
    {
        if (!Nari.Contains(productId)) return ReadFirmware(response);
        var data = Payload(response, FirmwareHeader);
        if (data.Length < VersionStart + 4 || data[0] != FirmwareTag || data.Slice(VersionStart, 4).ContainsAnyExceptInRange((byte)'0', (byte)'9'))
            throw new InvalidDataException("Nari returned an invalid four-digit firmware version.");
        var digits = data[VersionStart..];
        return new Version(digits[0] - '0', digits[1] - '0', digits[2] - '0', digits[3] - '0');
    }

    internal static Version ReadDockFirmware(ReadOnlySpan<byte> response) =>
        ReadFirmware(response, DockFirmwareHeader);

    private static Version ReadFirmware(ReadOnlySpan<byte> response, ReadOnlySpan<byte> header)
    {
        var data = Payload(response, header);
        if (data.Length < VersionStart + VersionLength || data[0] != FirmwareTag)
        {
            throw new InvalidDataException("AudioAvnera returned an invalid extended firmware response.");
        }

        var text = Encoding.ASCII.GetString(data.Slice(VersionStart, VersionLength));
        if (!Version.TryParse(text, out var version))
        {
            throw new InvalidDataException($"AudioAvnera returned an invalid firmware version '{text}'.");
        }

        return version;
    }

    internal static string ReadSerialNumber(ReadOnlySpan<byte> response) =>
        ReadSerialNumber(response, SerialHeader);

    internal static string ReadDockSerialNumber(ReadOnlySpan<byte> response) =>
        ReadSerialNumber(response, DockSerialHeader);

    private static string ReadSerialNumber(ReadOnlySpan<byte> response, ReadOnlySpan<byte> header)
    {
        var data = Payload(response, header);
        var text = new StringBuilder();
        for (var index = SerialStart; index < data.Length && index < SerialStart + SerialLength; index++)
        {
            if (data[index] is >= 0x20 and < 0x7F)
            {
                text.Append((char)data[index]);
            }
        }

        return text.ToString();
    }

    internal static byte ReadEdition(ReadOnlySpan<byte> response) =>
        Payload(response, EditionHeader)[0];

    internal static byte ReadDockEdition(ReadOnlySpan<byte> response) =>
        Payload(response, DockEditionHeader)[0];

    internal static byte ReadLinkStatus(ReadOnlySpan<byte> response) =>
        Payload(response, LinkStatusHeader)[0];

    internal static (RazerChromaEffect Effect, byte Red, byte Green, byte Blue) ReadChromaEffect(
        ReadOnlySpan<byte> response)
    {
        var data = Payload(response, ChromaEffectHeader);
        if (data.Length < ColorLength)
        {
            throw new InvalidDataException("AudioAvnera returned a short Chroma effect response.");
        }

        return ((RazerChromaEffect)data[Effect], data[Rgb], data[Rgb + 1], data[Rgb + 2]);
    }

    internal static byte ReadChromaBrightness(ReadOnlySpan<byte> response)
    {
        var data = Payload(response, ChromaBrightnessHeader);
        if (data.Length < 1)
        {
            throw new InvalidDataException("AudioAvnera returned a short Chroma brightness response.");
        }

        return (byte)Math.Clamp((data[0] * 100 + 127) / 255, 0, 100);
    }

    internal static (byte Level, bool Charging) ReadBattery(ReadOnlySpan<byte> response)
    {
        var data = Payload(response, BatteryHeader);
        if (data.Length <= Level)
        {
            throw new InvalidDataException("AudioAvnera returned a short battery response.");
        }

        if (data[Level] > 100)
        {
            throw new InvalidDataException("AudioAvnera returned an invalid battery level.");
        }

        // Module 77337 keeps the charging flag in data[0]; the 2020 receiver
        // reports the power state in data[2] and sets bit 3 while charging.
        return (data[Level], data[State] == Charging || (data[Power] & ChargingMask) != 0);
    }

    internal static byte ReadSidetone(ReadOnlySpan<byte> response, ushort productId = 0)
    {
        var data = Payload(response, SidetoneHeader);
        if (data.Length < 1)
        {
            throw new InvalidDataException("AudioAvnera returned a short sidetone response.");
        }

        // Module 33688 maps the raw value -64..-20 to 0..100 percent.
        return (byte)Math.Clamp(((data[0] - Zero) * 100) / Wire.Range(productId), 0, 100);
    }

    internal static (bool Enabled, ushort Period) ReadSilenceDetection(ReadOnlySpan<byte> response)
    {
        var data = Payload(response, SilenceDetectionHeader);
        if (data.Length < WordLength)
        {
            throw new InvalidDataException("AudioAvnera returned a short silence-detection response.");
        }

        return (data[Enabled] != 0, BinaryPrimitives.ReadUInt16LittleEndian(data[Value..]));
    }

    internal static RazerHapticsControlState ReadHaptics(ReadOnlySpan<byte> response)
    {
        var data = Payload(response, HapticsHeader);
        if (data.Length < WordLength)
        {
            throw new InvalidDataException("AudioAvnera returned a short haptics response.");
        }

        // The bundle's UI stores hapticIntensity as 0..100 (default 50) and passes
        // it straight to setHapticsControl, which writes it into the 16-bit field.
        // Reading the raw word back therefore yields 0..100, not a 0..65535 gain.
        return new RazerHapticsControlState(
            data[Enabled] != 0,
            Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data[Value..]), (ushort)100));
    }
}
