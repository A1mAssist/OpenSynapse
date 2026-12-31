using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerChromaWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// The class 0x0F Chroma commands the middleware sends to wired keyboards and headsets.
/// The payload is [profileId, regionId, effectId, flags, rate, colorCount, r, g, b...].
/// Values come from rzDevice25.ec1bc7b7fe16da2a014d.js: the get parser (zt) and the
/// set sender (Gt) both use this layout.
/// </summary>
public static class RazerLegacyChromaProtocol
{
    public static byte CommandClass => Wire.GetLegacyEffect.Class;
    private static readonly HidFeatureCommand PerLedGet = RazerHidStandardProtocol.Command("get-led-brightness"),
        PerLedSet = RazerHidStandardProtocol.Command("set-led-brightness");
    public const int MaxColors = 2;

    // The led-matrix keyboards (rzDevice25LedMatrix) take the whole-device effect on
    // class 0x03 command 0x0A instead of the class 0x0F effect command. The payload is
    // [effectId, flags, colours...]; ids come from the middleware UE enum.
    private static readonly HidFeatureCommand MatrixCommand = RazerMatrixWire.Standard.Encode(RazerHidLightingEffect.Off).Command;
    public static byte MatrixCommandClass => MatrixCommand.Class;
    public static byte MatrixSetEffectCommandId => MatrixCommand.Id;

    // The middleware only ever reads profile 1, region 0 (6737.*.js, BLE effect read).
    public const byte ReadProfileId = 1;
    public const byte ReadRegionId = 0;

    /// <summary>
    /// Switches the 320-byte ARGB controller to its custom-frame effect
    /// (class 0x0F, command 0x02, effect 0x08), the mode RazerHid enters before
    /// writing frames. It uses transaction 0x3F on this device.
    /// </summary>
    public static byte[] SetCustomFrameMode(byte transactionId) =>
        RazerArgbWireData.CreateModeRequest(transactionId);

    public static byte[] GetEffect(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.GetLegacyEffect, Wire.Address.Encode(ReadProfileId, ReadRegionId));

    /// <summary>
    /// The Esther/MarciT2H product code reads the region list with 0F:80 and then
    /// uses the first region for the class-0x03 brightness pair. The 0F:04 row in
    /// the shared table is not the call site those products use.
    /// </summary>
    public static byte[] GetRegionIds(byte transactionId) =>
        Wire.Regions.Create(transactionId);

    public static byte[] GetPerLedBrightness(byte transactionId, byte profileId, byte regionId) =>
        RazerFeatureReport.CreateRequest(transactionId, PerLedGet, Wire.Level.Encode(profileId, regionId));

    // The rzDevice25 path reads extended-matrix brightness with 0F:84 and
    // writes it with 0F:04: [profileId, regionId, raw]. 00EB uses this path.
    public static byte[] GetDirectBrightness(
        byte transactionId,
        byte profileId = ReadProfileId,
        byte regionId = 0) =>
        RazerMatrixWire.Control("get-brightness", new(Storage: profileId, Zone: regionId)).Create(transactionId);

    public static byte[] SetDirectBrightness(
        byte transactionId,
        byte percent,
        byte profileId = ReadProfileId,
        byte regionId = 0) =>
        RazerMatrixWire.Control("set-brightness", new(Storage: profileId, Zone: regionId,
            Brightness: ToDirectBrightnessLevel(percent))).Create(transactionId);

    public static byte ReadDirectBrightnessPercent(ReadOnlySpan<byte> response) =>
        (byte)Math.Ceiling(Wire.Arguments(response, Wire.Level.Size)[Wire.Level[2]] * 100d / 255d);

    public static byte ToDirectBrightnessLevel(byte percent) =>
        (byte)Math.Floor(Math.Clamp(percent, (byte)0, (byte)100) * 255d / 100d);

    public static byte[] SetPerLedBrightness(
        byte transactionId, byte profileId, byte regionId, byte percent) =>
        RazerFeatureReport.CreateRequest(transactionId, PerLedSet, Wire.Level.Encode(profileId, regionId,
            (byte)Math.Ceiling(Math.Clamp(percent, (byte)0, (byte)100) * 255d / 100d)));

    public static byte[] SetEffect(
        byte transactionId,
        RazerChromaEffect effect,
        ReadOnlySpan<byte> colors,
        byte profileId = ReadProfileId,
        byte regionId = ReadRegionId,
        byte? flags = null,
        byte rate = 0)
    {
        if (effect is not (RazerChromaEffect.Off or RazerChromaEffect.Static or
            RazerChromaEffect.Breathing or RazerChromaEffect.Spectrum or
            RazerChromaEffect.Wave or RazerChromaEffect.Starlight))
        {
            throw new ArgumentOutOfRangeException(nameof(effect), "Unsupported class 0x0F hardware effect.");
        }
        if (colors.Length % 3 != 0 || colors.Length / 3 > MaxColors)
        {
            throw new ArgumentException("Chroma effects take one or two RGB colors.", nameof(colors));
        }

        var colorCount = (byte)(colors.Length / 3);
        // The flags byte selects random (0), single-colour (1) or dual-colour (2)
        // breathing; leaving it at zero made every breathing request random.
        byte mode = flags ?? (effect switch
        {
            RazerChromaEffect.Breathing or RazerChromaEffect.Starlight => colorCount,
            RazerChromaEffect.Wave => 1,
            _ => 0,
        });
        return RazerMatrixWire.Extended.Encode("regional-effect", new(Storage: profileId, Zone: regionId,
            Effect: (byte)effect, Mode: mode, Speed: rate, Count: colorCount), colors).Create(transactionId);
    }

    /// <summary>
    /// The rzDevice25LedMatrix override of setChromaEffectCommon: Off/Spectrum carry the
    /// effect id alone, Static adds one colour, Breathing adds a flag byte and one or two
    /// colours. profileId and regionId never reach the wire on this dialect.
    /// </summary>
    public static byte[] SetMatrixEffect(
        byte transactionId,
        RazerChromaEffect effect,
        ReadOnlySpan<byte> colors,
        byte flags = 0)
    {
        if (colors.Length % 3 != 0 || colors.Length / 3 > MaxColors)
        {
            throw new ArgumentException("Chroma effects take one or two RGB colors.", nameof(colors));
        }

        var wire = RazerMatrixWire.Standard;
        var packet = effect switch
        {
            RazerChromaEffect.Off => wire.Encode(RazerHidLightingEffect.Off),
            RazerChromaEffect.Spectrum => wire.Encode(RazerHidLightingEffect.Spectrum),
            RazerChromaEffect.Static when colors.Length == 3 =>
                wire.Encode(RazerHidLightingEffect.Static, new(Primary: new(colors[0], colors[1], colors[2]))),
            RazerChromaEffect.Breathing when colors.Length == 3 =>
                wire.Encode("legacy-breathing-single", new(Mode: flags == 0 ? (byte)1 : flags,
                    Primary: new(colors[0], colors[1], colors[2]))),
            RazerChromaEffect.Breathing when colors.Length == 6 =>
                wire.Encode("legacy-breathing-dual", new(Mode: flags == 0 ? (byte)2 : flags,
                    Primary: new(colors[0], colors[1], colors[2]), Secondary: new(colors[3], colors[4], colors[5]))),
            _ => throw new ArgumentOutOfRangeException(
                nameof(effect), "The matrix dialect only defines Off, Static, Breathing and Spectrum."),
        };

        return packet.Create(transactionId);
    }

    public static (byte EffectId, byte Flags, byte Rate, byte[] Colors) ReadEffect(
        ReadOnlySpan<byte> response) => Wire.ReadEffect(response, Wire.LegacyEffectPrefix, MaxColors);

    public static byte ReadPerLedBrightnessPercent(ReadOnlySpan<byte> response) =>
        (byte)Math.Floor(Wire.Arguments(response, Wire.Level.Size)[Wire.Level[2]] * 100d / 255d);

    public static byte? ReadFirstRegionId(ReadOnlySpan<byte> response)
    {
        var data = Wire.Arguments(response, 0);
        return data.Length >= Wire.RegionRecordSize ? data[Wire.RegionId] : null;
    }

    internal static byte[] ReadRegionIds(ReadOnlySpan<byte> response)
    {
        var data = Wire.Arguments(response, 0);
        var ids = new byte[data.Length / Wire.RegionRecordSize];
        for (var i = 0; i < ids.Length; i++) ids[i] = data[i * Wire.RegionRecordSize + Wire.RegionId];
        return ids;
    }
}
