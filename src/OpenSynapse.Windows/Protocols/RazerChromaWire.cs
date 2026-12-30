using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Chroma-specific layouts. The shared matrix, standard and ARGB tables own common commands.</summary>
internal static class RazerChromaWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-chroma")
        .Object("commands", "standardEffect", "layouts", "read", "stripes", "leviathan");
    private static readonly PackJson Commands = Data["commands"].Object("get-effect", "get-brightness", "set-brightness",
        "get-legacy-effect", "get-regions", "get-color-table", "set-color-table", "get-rgb-max", "set-rgb-max", "set-sleep-led");
    private static HidFeatureCommand Command(string name) => HidFeatureCommand.Parse(Commands[name]);
    internal static readonly HidFeatureCommand GetEffect = Command("get-effect"), GetBrightness = Command("get-brightness"),
        SetBrightness = Command("set-brightness"), GetLegacyEffect = Command("get-legacy-effect"),
        GetColorTable = Command("get-color-table"), SetColorTable = Command("set-color-table"),
        GetRgbMax = Command("get-rgb-max"), SetRgbMax = Command("set-rgb-max"), SetSleep = Command("set-sleep-led");
    internal static readonly RazerMatrixWire.Packet Regions = new(Command("get-regions"), []);
    internal static readonly RazerMatrixWire.EffectsFormat StandardEffect = new(Data["standardEffect"]);

    private static readonly PackJson Layouts = Data["layouts"].Object("address", "level", "colorTable", "rgbMax", "sleep", "effect", "firmware", "rgb");
    internal static readonly Layout Address = new("address", 2), Level = new("level", 3), ColorTable = new("colorTable", 3),
        RgbMax = new("rgbMax", 6), Sleep = new("sleep", 4), Rgb = new("rgb", 3), Firmware = new("firmware", 2);
    private static readonly Layout Effect = new("effect", 4);
    private static readonly PackJson Read = Data["read"].Object("standardBrightnessRegion", "legacyEffectPrefix", "standardBrightness",
        "bladeBrightness", "dockBrightness", "battery", "serial", "regionRecordSize", "regionId");
    internal static readonly byte StandardBrightnessRegion = Read["standardBrightnessRegion"].Byte();
    internal static readonly int LegacyEffectPrefix = Read["legacyEffectPrefix"].Integer(0, GetLegacyEffect.Size - Effect.Size),
        StandardBrightness = Read["standardBrightness"].Integer(0, 79), Battery = Read["battery"].Integer(0, 79),
        Serial = Read["serial"].Integer(0, 79), RegionRecordSize = Read["regionRecordSize"].Integer(1, Regions.Command.Size),
        RegionId = Read["regionId"].Integer(0, RegionRecordSize - 1);
    private static readonly int BladeBrightness = Read["bladeBrightness"].Integer(0, 79), DockBrightness = Read["dockBrightness"].Integer(0, 79);
    internal static PackJson Stripes => Data["stripes"];

    private static readonly PackJson Leviathan = Data["leviathan"].Object("rowLimit", "effects");
    internal static readonly int RowLimit = Leviathan["rowLimit"].Integer(1, 25);
    private static readonly PackJson Effects = Leviathan["effects"].Object("Off", "Static", "BreathingDual", "Spectrum", "Wave", "Custom");
    private static readonly Dictionary<byte, RazerHidLightingEffect> ReadEffects = Effects.Element.EnumerateObject()
        .ToDictionary(entry => Effects[entry.Name].Byte(), entry => Enum.Parse<RazerHidLightingEffect>(entry.Name));

    internal static RazerHidLightingEffect? ReadLeviathanEffect(byte value) => ReadEffects.TryGetValue(value, out var effect) ? effect : null;

    internal static byte ReadLightingBrightness(string builder, ReadOnlySpan<byte> response)
    {
        var offset = builder switch
        {
            "razer_chroma_misc_get_dock_brightness" => DockBrightness,
            "razer_chroma_misc_get_blade_brightness" => BladeBrightness,
            _ => Level[2],
        };
        return RazerHidStandardProtocol.Arguments(response, (byte)(offset + 1))[offset];
    }

    internal static byte[] RowColors(IReadOnlyList<RazerHidColor> colors)
    {
        var bytes = new byte[colors.Count * Rgb.Size];
        for (var index = 0; index < colors.Count; index++)
        {
            var offset = index * Rgb.Size;
            bytes[offset + Rgb[0]] = colors[index].Red;
            bytes[offset + Rgb[1]] = colors[index].Green;
            bytes[offset + Rgb[2]] = colors[index].Blue;
        }
        return bytes;
    }

    internal static (byte Id, byte Flags, byte Rate, byte[] Colors) ReadEffect(ReadOnlySpan<byte> response, int prefix, int maxColors)
    {
        var data = Arguments(response, prefix + Effect.Size)[prefix..];
        var count = data[Effect[3]];
        if (count > maxColors || data.Length < Effect.Size + count * Rgb.Size)
            throw new InvalidDataException($"Chroma effect declares {count} colors.");
        return (data[Effect[0]], data[Effect[1]], data[Effect[2]], data.Slice(Effect.Size, count * Rgb.Size).ToArray());
    }

    // The Chroma transport already validated the reply. Its readers only inspect the declared payload.
    internal static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response, int minimum)
    {
        if (response.Length != RazerFeatureReport.Length)
            throw new InvalidDataException($"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        var size = response[RazerFeatureReport.DataSizeOffset];
        if (size < minimum || size > 80)
            throw new InvalidDataException($"Razer response declares {size} data bytes; expected {minimum} through 80.");
        return response.Slice(RazerFeatureReport.ArgumentsOffset, size);
    }

    // Each array maps semantic field order to wire offsets. The trailing color bytes are not reordered.
    internal sealed class Layout
    {
        private readonly int[] _offsets;
        internal int this[int field] => _offsets[field];
        internal int Size => _offsets.Length;

        internal Layout(string name, int count)
        {
            var source = Layouts[name];
            _offsets = source.Array(count, count).Select(item => item.Integer(0, count - 1)).ToArray();
            if (_offsets.Distinct().Count() != count) throw source.Error("overlap");
        }

        internal byte[] Encode(params ReadOnlySpan<byte> values)
        {
            var payload = new byte[Size];
            for (var i = 0; i < values.Length; i++) payload[_offsets[i]] = values[i];
            return payload;
        }
    }
}
