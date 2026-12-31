namespace OpenSynapse.Windows.Protocols;

/// <summary>The middleware's shared Chroma effect ids (chunk 79151).</summary>
public enum RazerGamepadChromaEffect : byte
{
    Off = 0,
    Static = 1,
    Breathing = 2,
    Spectrum = 3,
    Wave = 4,
    Reactive = 5,
    BasicRipple = 6,
    Starlight = 7,
    CustomFrame = 8,
    Fire = 9,
    AudioMeter = 10,
    Immersive = 11,
    Wheel = 12,
    StaticExtended = 13,
}

public readonly record struct RazerGamepadChromaRegion(
    byte RegionId,
    byte UpdateRate,
    byte DataType,
    byte ArrayX,
    byte ArrayY);

public sealed record RazerGamepadChromaEffectState(
    byte RegionId,
    byte EffectId,
    byte Flags,
    byte Rate,
    IReadOnlyList<RazerRgb> Colors);

public static partial class RazerGamepadProtocol
{
    public const byte ChromaCommandClass = 0x0F;

    public static byte[] CreateGetChromaRegionIdListRequest(byte transactionId) =>
        Create(transactionId, Command.ChromaRegionIdsGet);

    public static byte[] CreateGetChromaEffectIdListRequest(byte transactionId, byte regionId) =>
        Create(transactionId, Command.ChromaEffectIdsGet, Wire.Single, [regionId]);

    public static byte[] CreateGetChromaEffectRequest(byte transactionId, byte profileId, byte regionId) =>
        Create(transactionId, Command.ChromaEffectGet, Wire.ChromaEffect, [profileId, regionId]);

    public static byte[] CreateSetChromaEffectRequest(
        byte transactionId, byte profileId, byte regionId, byte effectId, byte flags, byte rate,
        IReadOnlyList<RazerRgb> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        return CreateWithColors(transactionId, Command.ChromaEffectSet, Wire.ChromaEffect,
            [profileId, regionId, effectId, flags, rate, (ushort)colors.Count], colors);
    }

    public static byte[] CreateSetChromaFrameRequest(
        byte transactionId, byte profileId, byte regionId, byte row, byte start, byte end,
        IReadOnlyList<RazerRgb> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (start > end || colors.Count != end - start + 1)
            throw new ArgumentException("A Chroma frame row must cover every column from start through end.", nameof(colors));

        return CreateWithColors(transactionId, Command.ChromaFrameSet, Wire.ChromaFrame,
            [profileId, regionId, row, start, end], colors);
    }

    private static byte[] CreateWithColors(byte tx, Command command, FieldLayout header,
        ReadOnlySpan<ushort> fields, IReadOnlyList<RazerRgb> colors)
    {
        var rgb = Wire.Rgb;
        if (colors.Count > (PayloadCapacity - header.Length) / rgb.Length)
            throw new ArgumentOutOfRangeException(nameof(colors));
        var colorBytes = colors.Count * rgb.Length;
        var arguments = new byte[header.Length + colorBytes];
        header.Write(arguments, fields);
        Span<ushort> channels = stackalloc ushort[3];
        for (var index = 0; index < colors.Count; index++)
        {
            var color = colors[index];
            channels[0] = color.Red;
            channels[1] = color.Green;
            channels[2] = color.Blue;
            rgb.Write(arguments.AsSpan(header.Length + index * rgb.Length), channels);
        }
        return Create(tx, command, arguments, colorBytes);
    }

    public static byte[] CreateGetChromaBrightnessRequest(byte transactionId, byte profileId, byte regionId) =>
        Create(transactionId, Command.ChromaBrightnessGet, Wire.ProfileControlValue, [profileId, regionId]);

    public static byte[] CreateSetChromaBrightnessRequest(byte transactionId, byte profileId, byte regionId, byte wireBrightness) =>
        Create(transactionId, Command.ChromaBrightnessSet, Wire.ProfileControlValue, [profileId, regionId, wireBrightness]);

    public static IReadOnlyList<RazerGamepadChromaRegion> ReadChromaRegionList(ReadOnlySpan<byte> response)
    {
        var layout = Wire.ChromaRegion;
        var data = ReadData(response);
        if (data.Length % layout.Length != 0)
            throw new InvalidDataException("The gamepad Chroma region list is malformed.");

        var regions = new RazerGamepadChromaRegion[data.Length / layout.Length];
        for (var index = 0; index < regions.Length; index++)
        {
            var row = data[(index * layout.Length)..];
            regions[index] = new(layout.ReadByte(row, 0), layout.ReadByte(row, 1), layout.ReadByte(row, 2),
                layout.ReadByte(row, 3), layout.ReadByte(row, 4));
        }
        return regions;
    }

    public static IReadOnlyList<byte> ReadChromaEffectIdList(ReadOnlySpan<byte> response)
    {
        var data = ReadData(response);
        var headerLength = Wire.Single.Length;
        return data.Length <= headerLength ? [] : data[headerLength..].ToArray();
    }

    public static RazerGamepadChromaEffectState ReadChromaEffect(ReadOnlySpan<byte> response)
    {
        var layout = Wire.ChromaEffect;
        var rgb = Wire.Rgb;
        var data = ReadData(response, layout.Length);
        var colorCount = layout.ReadByte(data, 5);
        if (layout.Length + colorCount * rgb.Length > data.Length)
            throw new InvalidDataException("The gamepad Chroma effect colour array is truncated.");

        var colors = new RazerRgb[colorCount];
        for (var index = 0; index < colors.Length; index++)
        {
            var color = data[(layout.Length + index * rgb.Length)..];
            colors[index] = new(rgb.ReadByte(color, 0), rgb.ReadByte(color, 1), rgb.ReadByte(color, 2));
        }
        return new(layout.ReadByte(data, 1), layout.ReadByte(data, 2), layout.ReadByte(data, 3), layout.ReadByte(data, 4), colors);
    }

    public static byte ReadChromaBrightness(ReadOnlySpan<byte> response) =>
        Wire.ProfileControlValue.ReadByte(ReadData(response, Wire.ProfileControlValue.Length), 2);
}
