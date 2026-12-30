using System.Collections.Frozen;

namespace OpenSynapse.Core.DevicePacks;

// Host evidence describes the attached device. Rules publish UI capabilities, never I/O permissions.
internal sealed class HidCapabilityRules<TDevice, TCapability> where TCapability : struct, Enum
{
    private sealed record Rule(string[] Grant, string[] Sources, string[] AllSources, string[] Commands,
        string[] AllCommands, string[] When, string[] Unless);

    private readonly Dictionary<string, TCapability> _names = Enum.GetValues<TCapability>().ToDictionary(x => x.ToString());
    private readonly (string Name, FrozenSet<ushort> Ids)[] _products;
    private readonly KeyValuePair<string, Func<TDevice, bool>>[] _evidence;
    private readonly Rule[] _rules;

    internal HidCapabilityRules(PackJson data, Dictionary<string, Func<TDevice, bool>> evidence)
    {
        data.Object("products", "rules");
        _evidence = evidence.ToArray();
        var known = evidence.Keys.ToHashSet(StringComparer.Ordinal);
        _products = data["products"].Array(0, 128).Select(row =>
        {
            var name = row.Object("name", "ids")["name"].Identifier();
            var ids = row["ids"].Array(1, 512);
            var set = ids.Select(v => v.HexId()).ToFrozenSet();
            if (!known.Add(name) || set.Count != ids.Length) throw row.Error("duplicate-product-or-group");
            return (name, set);
        }).ToArray();
        if (known.Overlaps(_names.Keys)) throw data.Error("ambiguous-evidence");
        _rules = data["rules"].Array(1, 256).Select(row =>
        {
            row.Object("grant", "sources", "allSources", "commands", "allCommands", "when", "unless");
            string[] Read(string key)
            {
                if (key != "grant" && !row.Has(key)) return [];
                var values = row[key].Array(1, 32).Select(v => v.Text()).ToArray();
                if (values.Distinct().Count() != values.Length) throw row[key].Error("duplicate-value");
                return values;
            }
            var rule = new Rule(Read("grant"), Read("sources"), Read("allSources"), Read("commands"),
                Read("allCommands"), Read("when"), Read("unless"));
            if (rule.Sources.Length + rule.AllSources.Length + rule.Commands.Length + rule.AllCommands.Length + rule.When.Length == 0)
                throw row.Error("missing-evidence");
            if (rule.When.Intersect(rule.Unless).Any() || !known.IsSupersetOf(rule.When) || !known.IsSupersetOf(rule.Unless))
                throw row.Error("invalid-condition");
            foreach (var name in rule.Grant)
                if (!_names.ContainsKey(name) || !known.Add(name)) throw row.Error("unknown-or-duplicate-capability");
            return rule;
        }).ToArray();
    }

    internal FrozenSet<TCapability> Resolve(TDevice device, ushort productId, Func<string, bool> source, Func<string, bool> command)
    {
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, test) in _evidence)
            if (test(device)) matched.Add(name);
        foreach (var (name, ids) in _products)
            if (ids.Contains(productId)) matched.Add(name);

        // Only earlier grants may be referenced, so resolution always completes in a single pass.
        foreach (var rule in _rules)
        {
            if ((rule.When.Length == 0 || matched.Overlaps(rule.When)) && !matched.Overlaps(rule.Unless) &&
                (rule.Sources.Length == 0 || rule.Sources.Any(source)) && rule.AllSources.All(source) &&
                (rule.Commands.Length == 0 || rule.Commands.Any(command)) && rule.AllCommands.All(command))
                matched.UnionWith(rule.Grant);
        }
        return matched.Where(_names.ContainsKey).Select(name => _names[name]).ToFrozenSet();
    }
}
