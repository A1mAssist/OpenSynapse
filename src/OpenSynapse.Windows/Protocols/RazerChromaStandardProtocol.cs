using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerChromaWire;

namespace OpenSynapse.Windows.Protocols;

public enum RazerChromaEffect : byte
{
    Off = 0,
    Static = 1,
    Breathing = 2,
    Spectrum = 3,
    Wave = 4,
    Starlight = 7,
    CustomFrame = 8,
    Fire = 9,
    AudioMeter = 10,
    /// <summary>Wheel/rotation; only the engine-rendered dialects use it.</summary>
    Wheel = 12,
}

/// <summary>
/// The class 0x10 Chroma commands the middleware uses for mice, keyboards, lamps,
/// ARGB controllers and docks. The effect payload is
/// [effectId, flags, rate, colorCount, r, g, b, ...]; brightness is a single 0..255 byte
/// that the middleware reports as a percentage.
/// </summary>
public static class RazerChromaStandardProtocol
{
    public static byte CommandClass => Wire.GetEffect.Class;
    public static byte BatteryCommandClass => RazerProtocol25FeatureProtocol.Command("battery").Class;
    public static byte DeviceCommandClass => Firmware.Class;
    private static readonly HidFeatureCommand Firmware = RazerHidStandardProtocol.Command("firmware-extended"),
        Serial = RazerHidStandardProtocol.Command("serial");
    public const int MaxColors = 2;

    // profileId and regionId are the first two arguments on every class-0x10
    // command. Omitting them makes firmware such as the Basilisk V4 answer
    // 10:83/10:85 with an empty payload and reject 10:03 with status 0x05.
    public static byte[] GetEffect(byte transactionId) =>
        GetEffect(transactionId, 0, 0);

    public static byte[] GetEffect(byte transactionId, byte profileId, byte regionId) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.GetEffect, Wire.Address.Encode(profileId, regionId));

    public static byte[] SetEffect(
        byte transactionId,
        RazerChromaEffect effect,
        ReadOnlySpan<byte> colors,
        byte flags = 0,
        byte rate = 0,
        byte profileId = 0,
        byte regionId = 0)
    {
        if (!Enum.IsDefined(effect))
        {
            throw new ArgumentOutOfRangeException(nameof(effect));
        }
        if (colors.Length % 3 != 0 || colors.Length / 3 > MaxColors)
        {
            throw new ArgumentException("Chroma effects take one or two RGB colors.", nameof(colors));
        }

        return Wire.StandardEffect.Encode("regional-effect", new(Storage: profileId, Zone: regionId,
            Effect: (byte)effect, Mode: flags, Speed: rate, Count: (byte)(colors.Length / 3)), colors).Create(transactionId);
    }

    public static byte[] GetBrightness(byte transactionId) =>
        GetBrightness(transactionId, 0, Wire.StandardBrightnessRegion);

    public static byte[] GetBrightness(byte transactionId, byte profileId, byte regionId) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.GetBrightness, Wire.Address.Encode(profileId, regionId));

    public static byte[] SetBrightness(
        byte transactionId,
        byte level,
        byte profileId = 0,
        byte regionId = 0) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.SetBrightness, Wire.Level.Encode(profileId, regionId, level));

    public static (RazerChromaEffect Effect, byte Flags, byte Rate, byte[] Colors) ReadEffect(
        ReadOnlySpan<byte> response)
    {
        var value = Wire.ReadEffect(response, 0, MaxColors);
        return ((RazerChromaEffect)value.Id, value.Flags, value.Rate, value.Colors);
    }

    // The firmware stores brightness as 0..255; the middleware shows it as a percentage.
    public static byte ReadBrightnessPercent(ReadOnlySpan<byte> response)
    {
        var raw = Wire.Arguments(response, Wire.StandardBrightness + 1)[Wire.StandardBrightness];
        return (byte)Math.Round(raw * 100d / 255d);
    }

    public static byte[] GetBatteryLevel(byte transactionId) =>
        RazerProtocol25FeatureProtocol.CreateCommand(transactionId, "battery");

    public static byte[] GetChargingStatus(byte transactionId) =>
        RazerProtocol25FeatureProtocol.CreateCommand(transactionId, "charging");

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> response) =>
        (byte)(Wire.Arguments(response, Wire.Battery + 1)[Wire.Battery] * 100 / 255);

    public static bool ReadCharging(ReadOnlySpan<byte> response) =>
        Wire.Arguments(response, Wire.Battery + 1)[Wire.Battery] != 0;

    public static byte[] GetFirmware(byte transactionId) => RazerFeatureReport.CreateRequest(transactionId, Firmware);

    public static byte[] GetSerialNumber(byte transactionId) => RazerFeatureReport.CreateRequest(transactionId, Serial);

    public static System.Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        var data = Wire.Arguments(response, Wire.Firmware.Size);
        return new System.Version(data[Wire.Firmware[0]], data[Wire.Firmware[1]]);
    }

    public static string ReadSerialNumber(ReadOnlySpan<byte> response)
    {
        var data = Wire.Arguments(response, Wire.Serial + 1)[Wire.Serial..];
        var end = 0;
        while (end < data.Length && data[end] != 0 && data[end] is >= 0x20 and < 0x7F)
        {
            end++;
        }

        return System.Text.Encoding.ASCII.GetString(data[..end]).Trim();
    }

    public static byte ToBrightnessLevel(byte percent) =>
        (byte)Math.Floor(Math.Clamp(percent, (byte)0, (byte)100) * 255d / 100d);
}
