using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Xbox GIP headset channels exposed by Razer.Audio.Simone.Control.dll.
/// Native commands use GIP message id 0x0F and replies use 0x10, with 60-byte payloads.
/// The six dialects are distinct frame/response layouts; do not share a codec.
/// </summary>
public enum RazerGipHeadsetDialect
{
    Simone,
    SimoneX,
    ValkyrieT1T2,
    ValkyrieT3,
    OdessaT1R,
    Protocol40,
}

public readonly record struct RazerGipHeadsetCommands(
    ushort Firmware,
    ushort Battery,
    ushort Charging,
    ushort Link,
    ushort EqPresetRead,
    ushort EqPresetWrite,
    ushort EqBandsRead,
    ushort EqBandsWrite,
    ushort SidetoneLevelRead,
    ushort SidetoneLevelWrite,
    ushort SidetoneSwitchRead,
    ushort SidetoneSwitchWrite,
    ushort AncRead,
    ushort AncWrite,
    ushort DndRead,
    ushort DndWrite);

/// <summary>
/// Wire codec for the native GIP headset families. Command numbers are the exact
/// 16-bit values on the wire; Protocol40 packs its class in the high byte and id in
/// the low byte.
/// </summary>
public static partial class RazerGipHeadsetProtocol
{
    public const byte ReportId = 0x0F;
    public const byte ResponseMessageId = 0x10;
    public const int FrameLength = 60;
    public const int TenBandCount = 10;
    public const int FiveBandCount = 5;

    private static readonly PackJson Definition = TrustedHidData.Load("razer-gip-headset").Object("dialects", "products", "frames", "readRequests", "scalarOffsets", "eq", "telemetry", "controls", "microphone", "microphoneProducts", "writePayloads");
    private static readonly Dictionary<string, (RazerGipHeadsetDialect Dialect, RazerGipHeadsetCommands Commands)> CommandTable =
        Definition["dialects"].Element.EnumerateObject().ToDictionary(x => x.Name, x =>
        {
            var dialect = Enum.GetValues<RazerGipHeadsetDialect>().Single(value =>
                string.Equals(value.ToString(), x.Name, StringComparison.OrdinalIgnoreCase));
            return (dialect, ParseCommands(Definition["dialects"][x.Name]));
        });
    private static readonly Dictionary<ushort, (RazerGipHeadsetDialect Dialect, RazerGipHeadsetCommands Commands)> ProductTable =
        Definition["products"].Element.EnumerateObject().ToDictionary(x => ParseHexKey(x.Name, Definition["products"]), x =>
        {
            var name = Definition["products"][x.Name].Text();
            return CommandTable.TryGetValue(name, out var entry) ? entry
                : throw Definition["products"][x.Name].Error("unknown-dialect");
        });

    private static ushort ParseHexKey(string key, PackJson table) =>
        key.Length == 4 && ushort.TryParse(key, System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture, out var id) && id != 0 ? id
            : throw table.Error("four-nonzero-hex-digits-required");

    private static RazerGipHeadsetCommands ParseCommands(PackJson json)
    {
        json.Object("firmware", "battery", "charging", "link", "eqPresetRead", "eqPresetWrite", "eqBandsRead", "eqBandsWrite", "sidetoneLevelRead", "sidetoneLevelWrite", "sidetoneSwitchRead", "sidetoneSwitchWrite", "ancRead", "ancWrite", "dndRead", "dndWrite");
        ushort U(string key) => json[key].Text() == "0000" ? (ushort)0 : json[key].HexId();
        return new(U("firmware"), U("battery"), U("charging"), U("link"), U("eqPresetRead"), U("eqPresetWrite"), U("eqBandsRead"), U("eqBandsWrite"), U("sidetoneLevelRead"), U("sidetoneLevelWrite"), U("sidetoneSwitchRead"), U("sidetoneSwitchWrite"), U("ancRead"), U("ancWrite"), U("dndRead"), U("dndWrite"));
    }

    public static bool IsSupported(ushort productId) => ProductTable.ContainsKey(productId);

    private static (RazerGipHeadsetDialect Dialect, RazerGipHeadsetCommands Commands) Product(ushort productId) =>
        ProductTable.TryGetValue(productId, out var entry) ? entry
            : throw new NotSupportedException($"Product {productId:X4} is not a GIP headset.");

    public static RazerGipHeadsetDialect ResolveDialect(ushort productId) => Product(productId).Dialect;

    public static RazerGipHeadsetCommands Commands(ushort productId) => Product(productId).Commands;

    private static readonly Dictionary<RazerGipHeadsetDialect, FrameLayout> Frames = ByDialect("frames", x => new FrameLayout(x));
    private static readonly Dictionary<RazerGipHeadsetDialect, Dictionary<ushort, byte[]>> ReadRequests =
        ByDialect("readRequests", x => ByCommand(x, value => Bytes(value, FrameLength)));
    private static readonly Dictionary<RazerGipHeadsetDialect, Dictionary<ushort, int>> ScalarOffsets =
        ByDialect("scalarOffsets", x => ByCommand(x, value => value.Integer(0, FrameLength - 1)));
    private static readonly Dictionary<RazerGipHeadsetDialect, EqLayout> Equalizers = ByDialect("eq", x => new EqLayout(x));
    private static readonly PackJson Telemetry = Definition["telemetry"].Object("firmwareTailDialect", "firmwareThreeByteProducts",
        "dualBatteryProducts", "uint16BatteryDialect", "ancProducts");
    private static readonly RazerGipHeadsetDialect FirmwareTail = CommandTable[Telemetry["firmwareTailDialect"].Text()].Dialect;
    private static readonly RazerGipHeadsetDialect UInt16Battery = CommandTable[Telemetry["uint16BatteryDialect"].Text()].Dialect;
    private static readonly HashSet<ushort> ThreeByteFirmware = ProductSet(Telemetry["firmwareThreeByteProducts"]);
    private static readonly HashSet<ushort> DualBattery = ProductSet(Telemetry["dualBatteryProducts"]);
    private static readonly HashSet<ushort> AncProducts = ProductSet(Telemetry["ancProducts"]);

    private static HashSet<ushort> ProductSet(PackJson json) => json.Array(0, ProductTable.Count).Select(x =>
    {
        var pid = x.HexId();
        return ProductTable.ContainsKey(pid) ? pid : throw x.Error("unknown GIP product");
    }).ToHashSet();

    private static Dictionary<RazerGipHeadsetDialect, T> ByDialect<T>(string name, Func<PackJson, T> parse)
    {
        var table = Definition[name];
        return table.Element.EnumerateObject().ToDictionary(x => CommandTable[x.Name].Dialect, x => parse(table[x.Name]));
    }

    private static Dictionary<ushort, T> ByCommand<T>(PackJson table, Func<PackJson, T> parse) =>
        table.Element.EnumerateObject().ToDictionary(x => ParseHexKey(x.Name, table), x => parse(table[x.Name]));

    private sealed class EqLayout
    {
        internal readonly int Count, PresetOffset;
        internal readonly byte[] BandPrefix;
        internal readonly (double Minimum, double Maximum, double Step) Range;
        internal readonly double Bias;
        internal readonly bool Sign, Strict, Custom;

        internal EqLayout(PackJson json)
        {
            json.Object("count", "bandPrefix", "presetOffset", "range", "bias", "sign", "strict", "custom");
            Count = json["count"].Integer(1, FrameLength);
            BandPrefix = Bytes(json["bandPrefix"], FrameLength - Count);
            PresetOffset = json["presetOffset"].Integer(0, FrameLength - 1);
            var range = json["range"].Array(3, 3).Select(Number).ToArray();
            Range = (range[0], range[1], range[2]);
            if (Range.Step <= 0 || Range.Minimum > Range.Maximum) throw json["range"].Error("invalid EQ range");
            Bias = Number(json["bias"]);
            Sign = json["sign"].Boolean();
            Strict = json["strict"].Boolean();
            Custom = json["custom"].Boolean();
        }
    }

    private static double Number(PackJson json) => json.Element.ValueKind == System.Text.Json.JsonValueKind.Number &&
        json.Element.TryGetDouble(out var value) && double.IsFinite(value) ? value : throw json.Error("number-required");

    private static EqLayout Eq(ushort productId) => Equalizers[ResolveDialect(productId)];

    public static bool SupportsEqPreset(ushort productId) => Commands(productId).EqPresetWrite != 0;
    public static bool SupportsCustomEqPreset(ushort productId) => Eq(productId).Custom;
    public static bool SupportsEqBands(ushort productId) => IsSupported(productId);
    public static bool SupportsSidetone(ushort productId) => Commands(productId).SidetoneLevelWrite != 0;
    public static bool SupportsAnc(ushort productId) => AncProducts.Contains(productId);
    public static bool SupportsDnd(ushort productId) => Commands(productId).DndWrite != 0;
    public static int EqBandCount(ushort productId) => Eq(productId).Count;
    public static bool UsesSignMagnitudeEq(ushort productId) => Eq(productId).Sign;
    public static (double Minimum, double Maximum, double Step) EqRange(ushort productId) => Eq(productId).Range;

    public static byte EncodeEqBand(ushort productId, double decibels)
    {
        if (!double.IsFinite(decibels)) throw new ArgumentOutOfRangeException(nameof(decibels));
        var eq = Eq(productId);
        var (min, max, step) = eq.Range;
        if (!eq.Sign)
            return (byte)Math.Clamp((int)Math.Round((decibels + eq.Bias) / step), 0, (int)Math.Round((max + eq.Bias) / step));
        var rounded = Math.Clamp((int)Math.Round(decibels), (int)min, (int)max);
        return (byte)(rounded < 0 ? 0x80 | -rounded : rounded);
    }

    public static double DecodeEqBand(ushort productId, byte value)
    {
        var eq = Eq(productId);
        if (eq.Sign) return (value & 0x80) != 0 ? -(value & 0x7F) : value;
        if (eq.Strict && value > Math.Round((eq.Range.Maximum + eq.Bias) / eq.Range.Step))
            throw new InvalidDataException("GIP EQ step is outside its range.");
        return value * eq.Range.Step - eq.Bias;
    }

    public static byte[] CreateRead(ushort productId, ushort command)
    {
        var dialect = ResolveDialect(productId);
        return Frames[dialect].Encode(command, ReadRequests.GetValueOrDefault(dialect)?.GetValueOrDefault(command) ?? []);
    }

    public static byte[] CreateWrite(ushort productId, ushort command, ReadOnlySpan<byte> payload) =>
        Frames[ResolveDialect(productId)].Encode(command, payload);

    public static bool TryReadPayload(ushort productId, ReadOnlySpan<byte> frame, ushort command,
        out ReadOnlySpan<byte> payload, out bool retry)
    {
        payload = default;
        retry = false;
        return frame.Length >= FrameLength && Frames[ResolveDialect(productId)].TryRead(frame, command, out payload, out retry);
    }

    public static Version ReadFirmware(ushort productId, ReadOnlySpan<byte> payload)
    {
        var dialect = ResolveDialect(productId);
        if (ThreeByteFirmware.Contains(productId) && payload.Length >= 3)
            return new Version(payload[0], payload[1], payload[2]);
        if (dialect == FirmwareTail && payload.Length >= 24)
            return new Version(payload[20], payload[21], payload[22], payload[23]);
        return payload.Length switch
        {
            >= 4 => new Version(payload[0], payload[1], payload[2], payload[3]),
            3 => new Version(payload[0], payload[1], payload[2]),
            _ => throw new InvalidDataException($"GIP firmware response is {payload.Length} bytes, expected at least 3."),
        };
    }

    public static byte ReadBatteryPercent(ushort productId, ReadOnlySpan<byte> payload)
    {
        var dialect = ResolveDialect(productId);
        var value = ReadScalar(productId, Commands(productId).Battery, payload);
        if (dialect == UInt16Battery && (payload.Length < 2 || payload[1] != 0))
            throw new InvalidDataException("GIP battery response is not a percentage uint16.");
        if (value > 100) throw new InvalidDataException("GIP battery response is outside 0..100.");
        if (!DualBattery.Contains(productId)) return value;
        if (payload.Length < 2 || payload[1] > 100)
            throw new InvalidDataException("GIP earbud battery response needs two percentages.");
        return Math.Min(value, payload[1]);
    }

    internal static byte ReadScalar(ushort productId, ushort command, ReadOnlySpan<byte> payload)
    {
        var offset = ScalarOffsets.GetValueOrDefault(ResolveDialect(productId))?.GetValueOrDefault(command) ?? 0;
        return ReadAt(payload, offset);
    }

    private static byte ReadAt(ReadOnlySpan<byte> payload, int offset) => payload.Length > offset ? payload[offset]
        : throw new InvalidDataException($"GIP response needs at least {offset + 1} bytes.");

    public static byte ReadEqPreset(ushort productId, ReadOnlySpan<byte> payload) => ReadAt(payload, Eq(productId).PresetOffset);

    private sealed record PresetWrite(byte[] Prefix, int Preserve, bool CopySelector, bool VerifySelector);
    private sealed record WriteLayout(PresetWrite? Preset, byte[] Sidetone, byte[] Dnd, byte SidetoneOn);

    private static readonly Dictionary<RazerGipHeadsetDialect, WriteLayout> Writes = ByDialect("writePayloads", json =>
    {
        json.Object("preset", "sidetone", "dnd", "sidetoneOn");
        PresetWrite? preset = null;
        if (json.Has("preset"))
        {
            var rule = json["preset"].Object("prefix", "preserve", "copySelector", "verifySelector");
            if (rule.Has("prefix") == rule.Has("preserve")) throw rule.Error("choose one preset write layout");
            var prefix = rule.Has("prefix") ? Bytes(rule["prefix"], FrameLength - 1) : [];
            var preserve = rule.Has("preserve") ? rule["preserve"].Integer(1, FrameLength) : 0;
            var copySelector = rule.Has("copySelector") && rule["copySelector"].Boolean();
            if (copySelector && prefix.Length == 0) throw rule.Error("missing selector field");
            preset = new(prefix, preserve, copySelector, rule.Has("verifySelector") && rule["verifySelector"].Boolean());
        }
        return new WriteLayout(preset, Bytes(json["sidetone"], FrameLength - 1), Bytes(json["dnd"], FrameLength - 1),
            (byte)json["sidetoneOn"].Integer(1, byte.MaxValue));
    });

    private static WriteLayout Write(ushort pid) => Writes[ResolveDialect(pid)];
    internal static byte SidetoneOn(ushort pid) => Write(pid).SidetoneOn;
    internal static byte[] CreateSidetonePayload(ushort pid, byte value) => [..Write(pid).Sidetone, value];
    internal static byte[] CreateDndPayload(ushort pid, bool enabled) => [..Write(pid).Dnd, enabled ? (byte)1 : (byte)0];
    internal static bool VerifyPresetSelector(ushort pid) => Write(pid).Preset?.VerifySelector == true;

    internal static void ValidateEqPresetForWrite(ushort pid, ReadOnlySpan<byte> payload)
    {
        _ = ReadEqPreset(pid, payload);
        if (Write(pid).Preset is { Preserve: > 0 } rule && payload.Length < rule.Preserve)
            throw new InvalidDataException($"GIP EQ preset response is shorter than {rule.Preserve} bytes.");
    }

    internal static byte[] CreateEqPresetPayload(ushort pid, byte preset, ReadOnlySpan<byte> current)
    {
        var rule = Write(pid).Preset ?? throw new NotSupportedException("This GIP family has no EQ preset command.");
        ValidateEqPresetForWrite(pid, current);
        if (rule.Preserve > 0)
        {
            var result = current.ToArray();
            result[Eq(pid).PresetOffset] = preset;
            return result;
        }
        byte[] payload = [..rule.Prefix, preset];
        if (rule.CopySelector) payload[0] = current[0];
        return payload;
    }

    public static byte[] ReadEqBands(ushort productId, ReadOnlySpan<byte> payload)
    {
        var eq = Eq(productId);
        if (payload.Length < eq.BandPrefix.Length + eq.Count) throw new InvalidDataException("GIP EQ response is incomplete.");
        return payload.Slice(eq.BandPrefix.Length, eq.Count).ToArray();
    }

    public static byte[] CreateEqBandsPayload(ushort productId, IReadOnlyList<byte> bands)
    {
        var eq = Eq(productId);
        if (bands.Count != eq.Count) throw new ArgumentException($"GIP EQ needs {eq.Count} bands, got {bands.Count}.", nameof(bands));
        var payload = new byte[eq.BandPrefix.Length + eq.Count];
        eq.BandPrefix.CopyTo(payload, 0);
        for (var i = 0; i < bands.Count; i++) payload[eq.BandPrefix.Length + i] = bands[i];
        return payload;
    }
}
