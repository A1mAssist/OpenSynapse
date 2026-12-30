using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Match a route against the transactions and fixed argument prefixes actually exposed by the device.
// A zone chosen by the caller must have one best match; family priority applies only to defaults.
internal readonly record struct HidLightingInventory(
    DeviceCategory Category, byte Storage, byte DefaultZone, Func<byte, bool> KnownZone,
    IReadOnlyDictionary<string, byte> Transactions,
    IReadOnlyDictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>> Prefixes)
{
    internal (HidLightingBuilder Builder, byte Zone) Resolve(IReadOnlyList<HidLightingBuilder> builders, byte? requested)
    {
        if (requested is { } zone) return (Select(builders, zone) ?? throw Unsupported(), zone);
        if (Select(builders, DefaultZone) is { } first) return (first, DefaultZone);
        foreach (var builder in builders)
        {
            if (!Prefixes.TryGetValue(builder.Name, out var prefixes)) continue;
            foreach (var prefix in prefixes)
            {
                if (prefix.Length < 2 || prefix.Span[0] != Storage) continue;
                var candidate = prefix.Span[1];
                if (candidate != DefaultZone && KnownZone(candidate) && Select(builders, candidate) is { } match)
                    return (match, candidate);
            }
        }
        throw Unsupported();
    }

    internal (HidLightingBuilder Builder, byte Zone) DefaultEffect(IReadOnlyList<HidLightingBuilder> priority)
    {
        foreach (var builder in priority)
        {
            if (!Transactions.ContainsKey(builder.Name)) continue;
            var family = builder.Family!;
            if (family.DefaultZone) return (builder, DefaultZone);
            if (Prefixes.TryGetValue(builder.Name, out var own) && PreferredZone(own) is { } exact)
                return (builder, exact);
            // A selector may have fixed wire arguments unrelated to the physical zone.
            if (builder.Selector) return (builder, DefaultZone);
            if (PreferredZone(SiblingPrefixes(family)) is { } sibling) return (builder, sibling);
        }
        throw Unsupported();
    }

    private byte? PreferredZone(IEnumerable<ReadOnlyMemory<byte>> prefixes)
    {
        byte? fallback = null;
        foreach (var prefix in prefixes)
        {
            if (prefix.IsEmpty || prefix.Span[0] != Storage) continue;
            if (prefix.Length == 1) fallback = DefaultZone;
            else if (KnownZone(prefix.Span[1])) return prefix.Span[1];
        }
        return fallback;
    }

    private IEnumerable<ReadOnlyMemory<byte>> SiblingPrefixes(HidLightingFamily family) => Prefixes
        .Where(pair => pair.Key.StartsWith(family.Prefix, StringComparison.Ordinal)).SelectMany(pair => pair.Value);

    private HidLightingBuilder? Select(IReadOnlyList<HidLightingBuilder> builders, byte zone)
    {
        HidLightingBuilder? match = null;
        var score = 0;
        foreach (var builder in builders)
        {
            if (!Transactions.ContainsKey(builder.Name)) continue;
            var candidate = Score(builder, zone);
            if (candidate < score) continue;
            match = candidate > score ? builder : null;
            score = candidate;
        }
        return match;
    }

    private int Score(HidLightingBuilder builder, byte zone)
    {
        if (Prefixes.TryGetValue(builder.Name, out var prefixes))
        {
            var storageOnly = false;
            foreach (var prefix in prefixes)
            {
                if (prefix.IsEmpty || prefix.Span[0] != Storage) continue;
                if (prefix.Length == 1) storageOnly = true;
                else if (prefix.Span[1] == zone) return 4;
            }
            return storageOnly ? 3 : 0;
        }
        if (builder.Family?.DefaultZone == true ||
            builder.DefaultZone && (builder.Category is null || builder.Category == Category))
            return zone == DefaultZone ? 2 : 0;
        if (builder.Family is not { } family) return 1;
        if (builder.Selector && zone == DefaultZone) return 2;
        foreach (var prefix in SiblingPrefixes(family))
        {
            if (prefix.IsEmpty || prefix.Span[0] != Storage) continue;
            if (prefix.Length == 1 ? zone == DefaultZone : prefix.Span[1] == zone && KnownZone(zone)) return 2;
        }
        return 0;
    }

    private static NotSupportedException Unsupported() => new("No unambiguous lighting route for the requested storage and zone.");
}
