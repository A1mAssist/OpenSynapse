namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// The class 0x0F Chroma commands the middleware sends to wired keyboards and headsets.
/// The payload is [profileId, regionId, effectId, flags, rate, colorCount, r, g, b...].
/// Values come from rzDevice25.ec1bc7b7fe16da2a014d.js: the get parser (zt) and the
/// set sender (Gt) both use this layout.
/// </summary>
public static class RazerLegacyChromaProtocol
{
    public const byte CommandClass = 0x0F;
    private const byte PerLedCommandClass = 0x03;
    private const byte DirectBrightnessGetCommand = 0x84;
    private const byte DirectBrightnessSetCommand = 0x04;
    public const int MaxColors = 2;

    // The led-matrix keyboards (rzDevice25LedMatrix) take the whole-device effect on
    // class 0x03 command 0x0A instead of the class 0x0F effect command. The payload is
    // [effectId, flags, colours...]; ids come from the middleware UE enum.
    public const byte MatrixCommandClass = 0x03;
    public const byte MatrixSetEffectCommandId = 0x0A;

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
        RazerFeatureReport.CreateRequest(
            transactionId,
            80,
            CommandClass,
            0x82,
            [ReadProfileId, ReadRegionId]);

    /// <summary>
    /// The Esther/MarciT2H product code reads the region list with 0F:80 and then
    /// uses the first region for the class-0x03 brightness pair. The 0F:04 row in
    /// the shared table is not the call site those products use.
    /// </summary>
    public static byte[] GetRegionIds(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, 80, CommandClass, 0x80, []);

    public static byte[] GetPerLedBrightness(byte transactionId, byte profileId, byte regionId) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 3, PerLedCommandClass, 0x83, [profileId, regionId]);

    // The rzDevice25 path reads extended-matrix brightness with 0F:84 and
    // writes it with 0F:04: [profileId, regionId, raw]. 00EB uses this path.
    public static byte[] GetDirectBrightness(
        byte transactionId,
        byte profileId = ReadProfileId,
        byte regionId = 0) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 3, CommandClass, DirectBrightnessGetCommand, [profileId, regionId]);

    public static byte[] SetDirectBrightness(
        byte transactionId,
        byte percent,
        byte profileId = ReadProfileId,
        byte regionId = 0) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 3, CommandClass, DirectBrightnessSetCommand,
            [profileId, regionId, ToDirectBrightnessLevel(percent)]);

    public static byte ReadDirectBrightnessPercent(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        if (data.Length < 3)
        {
            throw new InvalidDataException(
                $"Extended brightness response has {data.Length} data bytes; 3 required.");
        }

        return (byte)Math.Ceiling(data[2] * 100d / 255d);
    }

    public static byte ToDirectBrightnessLevel(byte percent) =>
        (byte)Math.Floor(Math.Clamp(percent, (byte)0, (byte)100) * 255d / 100d);

    public static byte[] SetPerLedBrightness(
        byte transactionId, byte profileId, byte regionId, byte percent) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 3, PerLedCommandClass, 0x03,
            [profileId, regionId, (byte)Math.Ceiling(Math.Clamp(percent, (byte)0, (byte)100) * 255d / 100d)]);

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

        var arguments = new byte[6 + colors.Length];
        var colorCount = (byte)(colors.Length / 3);
        arguments[0] = profileId;
        arguments[1] = regionId;
        arguments[2] = (byte)effect;
        // The flags byte selects random (0), single-colour (1) or dual-colour (2)
        // breathing; leaving it at zero made every breathing request random.
        arguments[3] = flags ?? (effect switch
        {
            RazerChromaEffect.Breathing or RazerChromaEffect.Starlight => colorCount,
            RazerChromaEffect.Wave => 1,
            _ => 0,
        });
        arguments[4] = rate;
        arguments[5] = colorCount;
        colors.CopyTo(arguments.AsSpan(6));
        return RazerFeatureReport.CreateRequest(
            transactionId,
            (byte)arguments.Length,
            CommandClass,
            0x02,
            arguments);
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
        ReadOnlySpan<byte> response)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidDataException(
                $"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        }

        var declaredLength = response[6];
        if (declaredLength > 80)
        {
            throw new InvalidDataException($"Razer response declares {declaredLength} data bytes; 80 maximum.");
        }

        var data = response.Slice(RazerFeatureReport.ArgumentsOffset, declaredLength);
        if (data.Length < 6)
        {
            throw new InvalidDataException($"Razer response has {data.Length} data bytes; 6 required.");
        }

        var count = data[5];
        if (count > MaxColors || data.Length < 6 + (count * 3))
        {
            throw new InvalidDataException($"Chroma effect declares {count} colors.");
        }

        return (data[2], data[3], data[4], data.Slice(6, count * 3).ToArray());
    }

    public static byte ReadPerLedBrightnessPercent(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        if (data.Length < 3)
        {
            throw new InvalidDataException($"Per-LED brightness response has {data.Length} data bytes; 3 required.");
        }

        return (byte)Math.Floor(data[2] * 100d / 255d);
    }

    public static byte? ReadFirstRegionId(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        // The region list is a sequence of five-byte records; the first byte is the id.
        return data.Length >= 5 ? data[0] : null;
    }

    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidDataException(
                $"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        }

        var declaredLength = response[6];
        if (declaredLength > 80)
        {
            throw new InvalidDataException($"Razer response declares {declaredLength} data bytes; 80 maximum.");
        }

        return response.Slice(RazerFeatureReport.ArgumentsOffset, declaredLength);
    }
}
