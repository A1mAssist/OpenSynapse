using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Chroma-specific layouts. The shared matrix, standard and ARGB tables own common commands.</summary>
internal static class RazerChromaWire
{
    internal static readonly HidLightingRoutes<RazerHidLightingEffect, RazerHidLedZone, RazerHidClassicLedEffect> Lighting =
        new(TrustedHidData.Load("razer-lighting"), RazerHidLightingEffect.Off, RazerHidLightingEffect.Static, RazerHidLightingEffect.Custom);
    private static readonly PackJson Data = TrustedHidData.Load("razer-chroma")
        .Object("requestTransactions", "commands", "standardEffect", "layouts", "read", "stripes", "rowLimit", "directions", "regional");
    private static readonly Dictionary<ushort, (byte? Fixed, byte Prefix)> RequestTransactions =
        TrustedHidData.Products<(byte?, byte)>(Data["requestTransactions"], row => row.Has("fixed")
            ? (row.Object("ids", "fixed")["fixed"].Byte(), 0)
            : (null, row.Object("ids", "nonPairingPrefix")["nonPairingPrefix"].Byte()));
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
        "battery", "serial", "regionRecordSize", "regionId");
    internal static readonly byte StandardBrightnessRegion = Read["standardBrightnessRegion"].Byte();
    internal static readonly int LegacyEffectPrefix = Read["legacyEffectPrefix"].Integer(0, GetLegacyEffect.Size - Effect.Size),
        StandardBrightness = Read["standardBrightness"].Integer(0, 79), Battery = Read["battery"].Integer(0, 79),
        Serial = Read["serial"].Integer(0, 79), RegionRecordSize = Read["regionRecordSize"].Integer(1, Regions.Command.Size),
        RegionId = Read["regionId"].Integer(0, RegionRecordSize - 1);
    internal static PackJson Stripes => Data["stripes"];

    internal static readonly int RowLimit = Data["rowLimit"].Integer(1, 25);
    private static readonly PackJson Directions = Data["directions"].Object(Enum.GetNames<Devices.RazerWaveDirectionAxis>());
    private static readonly Dictionary<Devices.RazerWaveDirectionAxis, byte[]> Axes = Directions.Element.EnumerateObject()
        .ToDictionary(item => Enum.Parse<Devices.RazerWaveDirectionAxis>(item.Name),
            item => Directions[item.Name].Array(2, 2).Select(direction => direction.Byte()).ToArray());

    internal static byte Direction(Devices.RazerWaveDirectionAxis axis, byte direction) =>
        Axes.TryGetValue(axis, out var values) ? values[direction == 1 ? 0 : 1] : Math.Clamp(direction, (byte)1, (byte)2);

    // These overrides target the logical request. The receiver may have a different PID
    // and applies its own transaction rules later, without advancing its counter here.
    internal static void PrepareTransaction(ushort? productId, Span<byte> report)
    {
        if (productId is not ushort id || !RequestTransactions.TryGetValue(id, out var rule)) return;
        var frame = RazerFeatureReport.Frame;
        if (rule.Fixed is byte value) report[frame.TransactionOffset] = value;
        else if (!RazerFeatureTransport.Routing.Matches(
            new(0, 0, id, Class: report[frame.ClassOffset], Id: report[frame.IdOffset]), "pairing"))
            report[frame.TransactionOffset] |= rule.Prefix;
    }

    internal static class Regional
    {
        private static readonly PackJson Config = Data["regional"].Object("wire", "profile", "format", "row", "selector", "effects");
        private static readonly PackJson Wire = TrustedHidData.Load(Config["wire"].Identifier());
        private static readonly PackJson Wave = Wire["wave"].Object("forward", "reverse");
        private static readonly byte Forward = Wave["forward"].Byte(), Reverse = Wave["reverse"].Byte();
        private static readonly int EffectId = Wire["effectId"].Integer(Address.Size, GetLegacyEffect.Size - 1);
        private static readonly byte Transaction = Wire["transactionPlaceholder"].Byte();
        private static readonly RazerMatrixWire.EffectsFormat Format = RazerMatrixWire.Effect(Config["format"].Identifier());
        private static readonly RazerMatrixWire.RowFormat Row = RazerMatrixWire.Row(Config["row"].Identifier());
        private static readonly string Selector = Config["selector"].Identifier();
        private static readonly PackJson Effects = Config["effects"].Object(Enum.GetNames<RazerHidLightingEffect>());
        private static readonly Dictionary<byte, RazerHidLightingEffect> ReadEffects = Effects.Element.EnumerateObject()
            .ToDictionary(entry => Effects[entry.Name].Byte(), entry => Enum.Parse<RazerHidLightingEffect>(entry.Name));
        internal static readonly byte DefaultRegion = Wire["lightingRegion"].Byte(), ReportId = Wire["reportId"].Byte(),
            Profile = Config["profile"].Byte();

        internal static RazerHidLightingEffect? Decode(byte value) => ReadEffects.TryGetValue(value, out var effect) ? effect : null;

        internal static byte[] GetEffect(byte profileId, byte regionId) =>
            RazerFeatureReport.CreateRequest(Transaction, GetLegacyEffect, Address.Encode(profileId, regionId));

        internal static byte[] CreateEffect(byte regionId, RazerHidLightingEffect effect, byte direction,
            RazerHidColor primary, RazerHidColor secondary)
        {
            if (!ReadEffects.ContainsValue(effect)) throw new NotSupportedException($"Unsupported regional lighting effect: {effect}.");
            var fields = new RazerMatrixWire.Fields(Storage: Profile, Zone: regionId, Direction: direction == 1 ? Forward : Reverse,
                Primary: new(primary.Red, primary.Green, primary.Blue), Secondary: new(secondary.Red, secondary.Green, secondary.Blue));
            return Format.Encode(effect == RazerHidLightingEffect.Custom ? Selector : effect.ToString(), fields).Create(Transaction);
        }

        internal static byte[] CreateRow(byte profileId, byte regionId, byte row, byte startColumn, ReadOnlySpan<byte> rgb)
        {
            if (rgb.Length < Rgb.Size || rgb.Length > RowLimit * Rgb.Size || rgb.Length % Rgb.Size != 0)
                throw new ArgumentException($"A custom frame row must contain 1 to {RowLimit} RGB triples.", nameof(rgb));
            if (startColumn + rgb.Length / Rgb.Size - 1 > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(startColumn));
            return Row.Encode(true, row, startColumn, rgb, profileId, regionId).Create(Transaction);
        }

        internal static byte FirstRegion(ReadOnlySpan<byte> response) => AcceptedArguments(response, RegionId + 1)[RegionId];

        internal static byte ReadEffect(ReadOnlySpan<byte> response, out byte profileId, out byte regionId)
        {
            var arguments = AcceptedArguments(response, EffectId + 1);
            profileId = arguments[Address[0]];
            regionId = arguments[Address[1]];
            return arguments[EffectId];
        }

        // Transport already checked the command and transaction. Some profiles do not echo a checksum.
        internal static ReadOnlySpan<byte> AcceptedArguments(ReadOnlySpan<byte> response, int minimum)
        {
            if (!RazerFeatureReport.Frame.AcceptsStatus(response))
                throw new InvalidDataException("The feature response is invalid or unsuccessful.");
            return Arguments(response, minimum);
        }
    }

    internal static byte ReadLightingBrightness(string builder, ReadOnlySpan<byte> response)
    {
        var offset = Lighting.BrightnessOffset(builder, Level[2]);
        return RazerHidStandardProtocol.Arguments(response, (byte)(offset + 1))[offset];
    }

    internal static byte[] RowColors(IReadOnlyList<RazerHidColor> colors)
        => RowColors(colors, 0, colors.Count);

    internal static byte[] RowColors(IReadOnlyList<RazerHidColor> colors, int start, int count)
    {
        var bytes = new byte[count * Rgb.Size];
        for (var index = 0; index < count; index++)
        {
            var color = colors[start + index];
            var offset = index * Rgb.Size;
            bytes[offset + Rgb[0]] = color.Red;
            bytes[offset + Rgb[1]] = color.Green;
            bytes[offset + Rgb[2]] = color.Blue;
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
