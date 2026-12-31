namespace OpenSynapse.Core.DevicePacks;

// Catalog facts are supplied by the host. Conditions can only use earlier flags, never call code or loop.
internal sealed class HidTransactionRules
{
    internal enum SessionScope { Preserve, Shared, Handle }
    internal readonly record struct Input(ushort Vendor, ushort Physical, ushort Product = 0, string? Family = null,
        ulong Facts = 0, byte Class = 0, byte Id = 0, byte Requested = 0);

    internal readonly record struct Decision(byte[]? Values, byte? Fixed, bool Restart, SessionScope Scope, bool Separate)
    {
        internal byte Apply(byte requested, ref int sequence, bool fresh = false)
        {
            if (Values is null) return Fixed ?? requested;
            if (fresh && Restart) sequence = -1;
            return Advance(Values, ref sequence);
        }
    }

    private readonly record struct When(ulong All, ulong Any, ulong None)
    {
        internal bool Matches(ulong flags) =>
            (All & flags) == All && (Any == 0 || (Any & flags) != 0) && (None & flags) == 0;
    }

    private readonly Dictionary<string, ulong> _flags;
    private readonly (ulong Flag, When When, Func<Input, bool>? Check)[] _tests;
    private readonly (When When, SessionScope Scope)[] _sessions;
    private readonly (When When, Decision Choice)[] _routes;
    private readonly ulong _separate;
    private readonly byte[] _standard, _session;

    internal HidTransactionRules(PackJson data, Dictionary<string, ulong> catalog)
    {
        data.Object("counters", "standard", "session", "separate", "conditions", "scopes", "routes");
        _flags = new(catalog, StringComparer.Ordinal);
        if (_flags.Count >= 64 || _flags.Values.Aggregate(0UL, (mask, flag) => mask | flag) != (1UL << _flags.Count) - 1 ||
            _flags.Values.Any(flag => !System.Numerics.BitOperations.IsPow2(flag))) throw data.Error("invalid-host-flags");
        var counters = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var row in data["counters"].Array(1, 16))
        {
            row.Object("name", "min", "max", "reserved");
            var min = row["min"].Byte();
            var max = row["max"].Integer(min, byte.MaxValue);
            int[] reserved = row.Has("reserved") ? row["reserved"].Array(1, max - min).Select(x => x.Integer(min, max)).ToArray() : [];
            var values = Enumerable.Range(min, max - min + 1).Except(reserved).Select(n => (byte)n).ToArray();
            if (values.Length != max - min + 1 - reserved.Length || !counters.TryAdd(row["name"].Identifier(), values))
                throw row.Error("duplicate-counter-or-reservation");
        }
        byte[] Counter(PackJson id) => counters.GetValueOrDefault(id.Identifier()) ?? throw id.Error("unknown-counter");
        _standard = Counter(data["standard"]);
        _session = Counter(data["session"]);

        _tests = data["conditions"].Array(1, 64 - catalog.Count).Select(row =>
        {
            row.Object("name", "all", "any", "none", "vendor", "physical", "product", "family", "class", "commands", "requested");
            var when = Match(row);
            var test = Predicate(row);
            if (when == default && test is null) throw row.Error("empty-condition");
            var flag = 1UL << _flags.Count;
            if (!_flags.TryAdd(row["name"].Identifier(), flag)) throw row.Error("duplicate-condition");
            return (flag, when, test);
        }).ToArray();
        _separate = Flag(data["separate"]);
        _sessions = data["scopes"].Array(1, 32).Select(row =>
        {
            row.Object("all", "any", "none", "scope");
            return (Match(row), row["scope"].Text() switch
            {
                "shared" => SessionScope.Shared, "handle" => SessionScope.Handle, "preserve" => SessionScope.Preserve,
                _ => throw row["scope"].Error("unsupported-value"),
            });
        }).ToArray();
        _routes = data["routes"].Array(1, 64).Select(row =>
        {
            row.Object("all", "any", "none", "counter", "prefix", "restart", "fixed", "preserve");
            var when = Match(row);
            if (row.Has("counter"))
            {
                row.Object("all", "any", "none", "counter", "prefix", "restart");
                var values = Counter(row["counter"]);
                if (row.Has("prefix"))
                {
                    var prefix = row["prefix"].Byte();
                    if (values.Any(v => (v & prefix) != 0)) throw row.Error("overlapping-prefix");
                    values = values.Select(v => (byte)(v | prefix)).ToArray();
                }
                return (when, new Decision(values, null, row.Has("restart") && row["restart"].Boolean(), default, false));
            }
            if (row.Has("fixed"))
                return (when, new Decision(null, row.Object("all", "any", "none", "fixed")["fixed"].Byte(), false, default, false));
            if (!row.Object("all", "any", "none", "preserve")["preserve"].Boolean()) throw row.Error("missing-output");
            return (when, default(Decision));
        }).ToArray();
        if (Array.FindIndex(_sessions, r => r.When == default) != _sessions.Length - 1 ||
            Array.FindIndex(_routes, r => r.When == default) != _routes.Length - 1) throw data.Error("last-rule-must-be-default");
    }

    private ulong Flag(PackJson name) => _flags.TryGetValue(name.Identifier(), out var value) ? value : throw name.Error("unknown-condition");

    private When Match(PackJson row)
    {
        ulong Mask(string name) => row.Has(name) ? row[name].Array(1, 64).Aggregate(0UL, (mask, id) => mask | Flag(id)) : 0;
        var match = new When(Mask("all"), Mask("any"), Mask("none"));
        if ((match.None & (match.All | match.Any)) != 0) throw row.Error("contradictory-condition");
        return match;
    }

    private static Func<Input, bool>? Predicate(PackJson row)
    {
        var fields = row.Element.EnumerateObject().Where(p => p.Name is not ("name" or "all" or "any" or "none")).ToArray();
        if (fields.Length == 0) return null;
        if (fields.Length > 1) throw row.Error("one-field-per-condition");
        var key = fields[0].Name;
        var field = row[key];
        switch (key)
        {
            case "vendor":
                var vendor = field.HexId();
                return x => x.Vendor == vendor;
            case "physical":
            case "product":
                var products = field.Array(1, 256).Select(x => x.HexId()).ToHashSet();
                return key == "physical" ? x => products.Contains(x.Physical) : x => products.Contains(x.Product);
            case "family":
                var families = field.Array(1, 64).Select(x => x.Identifier()).ToHashSet(StringComparer.Ordinal);
                return x => x.Family is not null && families.Contains(x.Family);
            case "class":
                var commandClass = field.Byte();
                return x => x.Class == commandClass;
            case "commands":
                var commands = field.Array(1, 64).Select(x => x.Array(2, 2)).Select(pair => (pair[0].Byte(), pair[1].Byte())).ToHashSet();
                return x => commands.Contains((x.Class, x.Id));
            case "requested":
                var requested = field.Array(1, 256).Select(x => x.Byte()).ToHashSet();
                return x => requested.Contains(x.Requested);
            default: throw field.Error("unknown-field");
        }
    }

    private ulong Evaluate(Input input)
    {
        var flags = input.Facts;
        foreach (var (flag, when, check) in _tests)
            if (when.Matches(flags) && (check is null || check(input))) flags |= flag;
        return flags;
    }

    internal bool Matches(Input input, string condition) => (Evaluate(input) & _flags[condition]) != 0;

    internal Decision Select(Input input)
    {
        var flags = Evaluate(input);
        var session = SessionScope.Preserve;
        foreach (var (when, scope) in _sessions)
            if (when.Matches(flags)) { session = scope; break; }
        foreach (var (when, choice) in _routes)
            if (when.Matches(flags)) return choice with { Scope = session, Separate = (flags & _separate) != 0 };
        throw new InvalidOperationException("Missing transaction fallback.");
    }

    private static byte Advance(byte[] values, ref int sequence) =>
        values[unchecked((uint)Interlocked.Increment(ref sequence)) % values.Length];
    internal bool IsSessionValue(byte value) => _session.AsSpan().Contains(value);
    internal byte Next(ref int sequence) => Advance(_standard, ref sequence);
    internal byte NextSession(ref int sequence) => Advance(_session, ref sequence);
}
