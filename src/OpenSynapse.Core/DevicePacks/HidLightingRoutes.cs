using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal sealed record HidLightingFamily(string Prefix, string Format, int Priority, bool DefaultZone,
    bool Redirect, int? FixedStorage, byte Speed, byte ReactiveSpeed, string? SizedSelector);

internal sealed record HidLightingBuilder(string Name, HidLightingFamily? Family = null, bool Selector = false,
    string? Control = null, bool DefaultZone = false, DeviceCategory? Category = null);

internal sealed record HidLightingRow(string Name, string Format, bool ActualSize, bool SizeByProfile, bool Latch);

// Bind inventory keys once. The inventory still determines which transactions exist and which
// storage/zone prefixes are legal; the route catalogue must never grant a missing transaction.
internal sealed class HidLightingRoutes<TEffect, TZone, TClassic>
    where TEffect : struct, Enum where TZone : struct, Enum where TClassic : struct, Enum
{
    internal readonly record struct Profile(bool Sized, bool SoftwareBrightness, bool SingleRow, bool SwitchMode,
        bool ReportedRegion, TZone? From, TZone To);
    internal sealed record Classic(bool Color, TClassic? Mode, string[] Builders);
    internal sealed record Effect(string Capability, HidLightingBuilder[] Builders, HidLightingBuilder[] Priority, Classic? Fallback);

    private readonly Dictionary<string, string> _led = [];
    private readonly HashSet<string> _zoneBuilders = [];
    private readonly Dictionary<ushort, Profile> _products;
    private readonly Dictionary<TEffect, Effect> _effects = [];
    private readonly Dictionary<TClassic, TEffect> _classic = [];
    private readonly Dictionary<string, TEffect> _suffixes = [];
    private readonly Dictionary<TZone, string> _zones = [];
    private readonly Dictionary<string, int> _brightnessOffsets = [];
    private readonly HidLightingBuilder[] _read, _write;
    private readonly string _get, _set, _brightness;
    private readonly string[] _state;
    private readonly HidLightingFamily[] _families;

    internal (TZone Zone, string Name) ReadState { get; }
    internal (TZone Zone, string Name) ReadEffect { get; }
    internal HidLightingBuilder RegionRead { get; }
    internal HidLightingBuilder RegionWrite { get; }
    internal string Regions { get; }
    internal string ReadRegionEffect { get; }
    internal string WriteRegionEffect { get; }
    internal string Trigger { get; }
    internal string TriggerFormat { get; }
    internal HidLightingRow[] Rows { get; }
    internal bool StudioSized { get; }
    internal (string Off, string Static)[] StaticAliases { get; }

    internal HidLightingRoutes(PackJson data, TEffect off, TEffect constant, TEffect custom)
    {
        data.Object("led", "brightness", "families", "effects", "rows", "products", "studioSized", "zones", "source", "special");
        string[] keys = ["get-led-state", "set-led-state", "get-led-effect", "set-led-effect", "get-led-color",
            "set-led-color", "set-led-blinking", "get-led-brightness", "set-led-brightness"];
        var led = data["led"].Object(keys);
        foreach (var key in keys) _led.Add(key, led[key].Text());
        if (_led.Values.Distinct().Count() != keys.Length) throw led.Error("duplicate-led-builder");
        _zoneBuilders.UnionWith(_led.Values);

        var pairs = data["brightness"].Array(1, 16);
        _read = new HidLightingBuilder[pairs.Length];
        _write = new HidLightingBuilder[pairs.Length];
        var regional = -1;
        var names = new HashSet<string>();
        for (var i = 0; i < pairs.Length; i++)
        {
            var entry = pairs[i];
            if (entry.Has("led"))
            {
                if (!entry.Object("led")["led"].Boolean()) throw entry.Error("led-required");
                _read[i] = new(Led("get-led-brightness"));
                _write[i] = new(Led("set-led-brightness"));
            }
            else
            {
                entry.Object("read", "write", "get", "set", "offset", "defaultZone", "category", "regional");
                var restrict = Flag(entry, "defaultZone");
                DeviceCategory? category = entry.Has("category") ? Value<DeviceCategory>(entry["category"]) : null;
                if (category.HasValue && !restrict) throw entry.Error("category-without-zone-rule");
                _read[i] = new(entry["read"].Text(), Control: entry["get"].Identifier(), DefaultZone: restrict, Category: category);
                _write[i] = new(entry["write"].Text(), Control: entry["set"].Identifier(), DefaultZone: restrict, Category: category);
                if (Flag(entry, "regional"))
                {
                    if (regional >= 0) throw entry.Error("duplicate-regional-brightness");
                    regional = i;
                }
            }
            if (!names.Add(_read[i].Name) || !names.Add(_write[i].Name)) throw entry.Error("duplicate-brightness-builder");
            if (entry.Has("offset")) _brightnessOffsets.Add(_read[i].Name, entry["offset"].Integer(0, 79));
        }
        if (regional < 0) throw data["brightness"].Error("missing-regional-brightness");
        RegionRead = _read[regional];
        RegionWrite = _write[regional];
        _zoneBuilders.UnionWith(names);

        _families = data["families"].Array(1, 16).Select(row =>
        {
            row.Object("prefix", "format", "priority", "defaultZone", "redirect", "fixedStorage", "speed", "reactiveSpeed", "sizedSelector");
            return new HidLightingFamily(row["prefix"].Text(), row["format"].Identifier(), row["priority"].Integer(1, 16),
                Flag(row, "defaultZone"), Flag(row, "redirect"), row.Has("fixedStorage") ? row["fixedStorage"].Integer(0, 79) : null,
                (byte)row["speed"].Integer(1, 255), (byte)row["reactiveSpeed"].Integer(1, 255),
                row.Has("sizedSelector") ? row["sizedSelector"].Identifier() : null);
        }).ToArray();
        if (_families.Any(family => _families.Count(other => family.Priority == other.Priority ||
                family.Prefix.StartsWith(other.Prefix, StringComparison.Ordinal)) != 1))
            throw data["families"].Error("ambiguous-lighting-family");
        var effects = data["effects"].Object(Enum.GetNames<TEffect>());
        var suffixes = new HashSet<string>();
        foreach (var item in effects.Element.EnumerateObject())
        {
            var id = Enum.Parse<TEffect>(item.Name);
            var entry = effects[item.Name].Object("suffix", "capability", "zones", "classic");
            var suffix = entry["suffix"].Text();
            if (!suffixes.Add(suffix)) throw entry.Error("duplicate-effect-suffix");
            var builders = _families.Select(f => new HidLightingBuilder(f.Prefix + suffix, f, id.Equals(custom))).ToArray();
            Classic? fallback = null;
            if (entry.Has("classic"))
            {
                var rule = entry["classic"].Object("color", "mode");
                var color = Flag(rule, "color");
                TClassic? mode = rule.Has("mode") ? Value<TClassic>(rule["mode"]) : null;
                if (mode.HasValue == id.Equals(off) || color && !mode.HasValue ||
                    mode is { } value && !_classic.TryAdd(value, id)) throw rule.Error("invalid-classic-effect");
                var steps = new List<string> { Led("set-led-state") };
                if (color) steps.Add(Led("set-led-color"));
                if (mode.HasValue) steps.Add(Led("set-led-effect"));
                fallback = new(color, mode, steps.ToArray());
            }
            _effects.Add(id, new(entry["capability"].Text(), builders, builders.OrderBy(b => b.Family!.Priority).ToArray(), fallback));
            if (entry.Has("zones"))
                foreach (var alias in entry["zones"].Array(1, 16))
                    if (!_suffixes.TryAdd(alias.Text(), id)) throw alias.Error("duplicate-zone-suffix");
        }
        if (!_effects.ContainsKey(custom) || !_effects.ContainsKey(off) || !_effects.ContainsKey(constant))
            throw effects.Error("missing-matrix-effect");
        StaticAliases = _effects[off].Builders.Zip(_effects[constant].Builders, (a, b) => (a.Name, b.Name)).ToArray();

        Rows = data["rows"].Array(1, 16).Select(entry =>
        {
            entry.Object("builder", "format", "size", "latch");
            var mode = entry["size"].Text();
            if (mode is not ("fixed" or "actual" or "profile")) throw entry.Error("invalid-row-size");
            return new HidLightingRow(entry["builder"].Text(), entry["format"].Identifier(), mode == "actual", mode == "profile", Flag(entry, "latch"));
        }).ToArray();
        if (Rows.Select(r => r.Name).Distinct().Count() != Rows.Length) throw data["rows"].Error("duplicate-row-builder");
        _products = TrustedHidData.Products(data["products"], Product);
        StudioSized = data["studioSized"].Boolean();
        var zones = data["zones"].Object(Enum.GetNames<TZone>());
        foreach (var zone in zones.Element.EnumerateObject()) _zones.Add(Enum.Parse<TZone>(zone.Name), zones[zone.Name].Text());
        if (_zones.Values.Distinct().Count() != _zones.Count) throw zones.Error("duplicate-zone");
        var source = data["source"].Object("get", "set", "brightness", "state", "readState", "readEffect");
        _get = source["get"].Text();
        _set = source["set"].Text();
        _brightness = source["brightness"].Text();
        _state = source["state"].Array(1, 16).Select(x => x.Text()).ToArray();
        ReadState = Source(source["readState"]);
        ReadEffect = Source(source["readEffect"]);
        var special = data["special"].Object("regions", "readRegionEffect", "writeRegionEffect", "trigger");
        Regions = special["regions"].Text();
        ReadRegionEffect = special["readRegionEffect"].Text();
        WriteRegionEffect = special["writeRegionEffect"].Text();
        var trigger = special["trigger"].Object("builder", "format");
        Trigger = trigger["builder"].Text();
        TriggerFormat = trigger["format"].Identifier();
    }

    private static bool Flag(PackJson row, string key) => row.Has(key) && row[key].Boolean();
    private static T Value<T>(PackJson field) where T : struct, Enum =>
        Enum.TryParse<T>(field.Text(), out var value) && value.ToString() == field.Text() && Enum.IsDefined(value)
            ? value : throw field.Error("unknown-choice");
    private static (TZone, string) Source(PackJson row) => (Value<TZone>(row.Object("zone", "name")["zone"]), row["name"].Text());

    private static Profile Product(PackJson row)
    {
        row.Object("ids", "sized", "softwareBrightness", "singleRow", "switchMode", "reportedRegion", "writeZone");
        var single = Flag(row, "singleRow");
        var reported = Flag(row, "reportedRegion");
        if (reported && (single || row.Has("writeZone"))) throw row.Error("conflicting-region-policy");
        var redirect = row.Has("writeZone") ? row["writeZone"].Object("from", "to") : (PackJson?)null;
        return new(Flag(row, "sized"), Flag(row, "softwareBrightness"), single, Flag(row, "switchMode"), reported,
            redirect is { } zone ? Value<TZone>(zone["from"]) : null,
            redirect is { } target ? Value<TZone>(target["to"]) : default);
    }

    internal string Led(string command) => _led[command];
    internal Profile For(ushort product) => _products.GetValueOrDefault(product);
    internal bool UsesReportedRegion(ushort product) => For(product).ReportedRegion;
    internal IReadOnlyList<HidLightingBuilder> Brightness(bool write) => write ? _write : _read;
    internal int BrightnessOffset(string builder, int fallback) => _brightnessOffsets.GetValueOrDefault(builder, fallback);
    internal IEnumerable<string> BrightnessReaders(ushort productId) =>
        _read.Where(b => b != RegionRead || !UsesReportedRegion(productId)).Select(b => b.Name);
    internal bool HasZone(string builder) => _zoneBuilders.Contains(builder) ||
        _families.Any(f => builder.StartsWith(f.Prefix, StringComparison.Ordinal));
    internal Effect Get(TEffect effect) => _effects.TryGetValue(effect, out var rule) ? rule :
        throw new NotSupportedException($"Unsupported lighting effect: {effect}.");
    internal Classic? ClassicEffect(TEffect effect) => _effects.GetValueOrDefault(effect)?.Fallback;
    internal TEffect? ReadClassic(TClassic effect) => _classic.TryGetValue(effect, out var value) ? value : null;

    internal bool TryGetSource(string capability, out TZone zone, out TEffect? effect)
    {
        effect = null;
        foreach (var (id, name) in _zones)
        {
            var write = _set + name + "_";
            if (capability.StartsWith(write, StringComparison.Ordinal))
            {
                if (_suffixes.TryGetValue(capability[write.Length..], out var value)) effect = value;
            }
            else if (!capability.StartsWith(_get + name + "_", StringComparison.Ordinal)) continue;
            zone = id;
            return true;
        }
        zone = default;
        return false;
    }

    internal bool HasStateWriter(IReadOnlySet<string> source, TZone zone) => _zones.TryGetValue(zone, out var name) &&
        _state.Any(suffix => source.Contains(_set + name + "_" + suffix));

    internal bool HasBrightness(IReadOnlySet<string> source, TZone zone, bool write, bool isDefault)
    {
        var operation = write ? _set : _get;
        return isDefault && source.Contains(operation + _brightness) ||
            _zones.TryGetValue(zone, out var name) && source.Contains(operation + name + "_" + _brightness);
    }
}
