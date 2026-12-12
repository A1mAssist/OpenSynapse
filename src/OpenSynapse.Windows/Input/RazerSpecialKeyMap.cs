using System.Collections.Frozen;
using System.Text.Json;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// The mapping page uses its own button ids (0x0B DPI up, 0x0E profile switch),
/// while the private key stream reports the DKM code (32, 80). This map is generated
/// from each product bundle by <c>tools/Extract-RazerSpecialKeyMap.ps1</c>.
/// </summary>
internal static class RazerSpecialKeyMap
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
    private static readonly FrozenDictionary<ushort, Entry> Entries = Load();
    private static readonly FrozenDictionary<ushort, IReadOnlyDictionary<byte, byte>> Maps =
        Entries.ToFrozenDictionary(pair => pair.Key,
            pair => (IReadOnlyDictionary<byte, byte>)pair.Value.Keys.ToFrozenDictionary(
                key => Convert.ToByte(key.Key, 16), key => checked((byte)key.Value.Code)));
    private static readonly FrozenDictionary<ushort, IReadOnlyDictionary<int, string>> Labels =
        Entries.ToFrozenDictionary(pair => pair.Key,
            pair => (IReadOnlyDictionary<int, string>)pair.Value.Keys.Values
                .Where(key => !string.IsNullOrWhiteSpace(key.Label))
                .GroupBy(key => key.Code)
                .ToFrozenDictionary(group => group.Key, group => group.First().Label!));

    // Bundle anchors carry the private-key code (32 = DPI+) while the profile
    // reports the mapping button id (0x0B). The JSON proves the pair.
    private static readonly FrozenDictionary<ushort, IReadOnlyDictionary<byte, byte>> ButtonIdsByCode =
        Entries.ToFrozenDictionary(
            pair => pair.Key,
            pair => (IReadOnlyDictionary<byte, byte>)BuildButtonIds(pair.Value));

    private static Dictionary<byte, byte> BuildButtonIds(Entry entry)
    {
        var pairs = new List<(byte Button, byte Code)>();
        foreach (var (key, value) in entry.Keys)
        {
            var button = Convert.ToByte(key, 16);
            if (value.Code is >= 0 and <= byte.MaxValue)
                pairs.Add((button, (byte)value.Code));
            foreach (var alias in value.Aliases ?? [])
                if (alias is >= 0 and <= byte.MaxValue)
                    pairs.Add((button, (byte)alias));
        }

        return pairs
            .GroupBy(pair => pair.Code)
            .ToDictionary(group => group.Key, group => group
                .OrderBy(pair => pair.Button is >= 1 and <= 5 ? 1 : 0)
                .ThenBy(pair => pair.Button == pair.Code ? 1 : 0)
                .ThenBy(pair => pair.Button)
                .First().Button);
    }

    internal static bool TryResolve(ushort productId, byte mappingButtonId, out byte razerKeyCode)
    {
        if (Maps.TryGetValue(RazerProductAliases.Canonical(productId), out var keys) &&
            keys.TryGetValue(mappingButtonId, out razerKeyCode))
        {
            return true;
        }

        razerKeyCode = 0;
        return false;
    }

    internal static bool TryResolveButtonId(ushort productId, byte razerKeyCode, out byte mappingButtonId)
    {
        if (ButtonIdsByCode.TryGetValue(RazerProductAliases.Canonical(productId), out var keys) &&
            keys.TryGetValue(razerKeyCode, out mappingButtonId))
        {
            return true;
        }

        mappingButtonId = 0;
        return false;
    }

    /// <summary>The bundle anchor this map was generated from, for staleness checks only.</summary>
    internal static bool TryGetEmbeddedSource(ushort productId, out string source)
    {
        source = Entries.GetValueOrDefault(RazerProductAliases.Canonical(productId))?.Source ?? "";
        return source.Length > 0;
    }

    internal static bool TryGetLabels(ushort productId, out IReadOnlyDictionary<int, string> labels) =>
        Labels.TryGetValue(RazerProductAliases.Canonical(productId), out labels!);

    internal static ushort CatalogProductId(ushort productId) =>
        Entries.TryGetValue(productId, out var entry) && entry.CatalogPid is { } catalog
            ? Convert.ToUInt16(catalog, 16)
            : RazerProductAliases.Canonical(productId);

    private static FrozenDictionary<ushort, Entry> Load()
    {
        var assembly = typeof(RazerSpecialKeyMap).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith(".Devices.RazerHid.mapping-private-keys.json",
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Missing embedded mapping-private-keys.json.");
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Cannot open {resourceName}.");
        var entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(stream, JsonOptions)
            ?? throw new InvalidOperationException("mapping-private-keys.json is empty.");

        return entries.ToFrozenDictionary(pair => Convert.ToUInt16(pair.Key, 16), pair => pair.Value);
    }

    private sealed record Entry(string? Source, Dictionary<string, KeyEntry> Keys, string? CatalogPid);
    private sealed record KeyEntry(int Code, string? Label, int[]? Aliases = null);
}
