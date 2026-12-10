namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Applies and merges the user's device order without letting offline devices
/// fall out of the saved list every time the connected set changes.
/// </summary>
internal static class DeviceNavigationOrder
{
    internal static IReadOnlyList<T> Apply<T>(
        IEnumerable<T> rows,
        IReadOnlyList<string> order,
        Func<T, string> key,
        Func<T, bool> pinned)
    {
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var item in order)
        {
            ranks.TryAdd(item, index++);
        }

        return rows
            .OrderBy(row => pinned(row) ? 0 : 1)
            .ThenBy(row => ranks.TryGetValue(key(row), out var rank) ? rank : int.MaxValue)
            .ToArray();
    }

    internal static List<string> Merge(
        IReadOnlyList<string> current,
        IReadOnlyList<string> visibleKeys)
    {
        var live = visibleKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var merged = new List<string>(visibleKeys.Count + current.Count);
        var inserted = false;
        foreach (var key in current)
        {
            if (!live.Contains(key))
            {
                merged.Add(key);
                continue;
            }

            if (!inserted)
            {
                merged.AddRange(visibleKeys);
                inserted = true;
            }
        }

        if (!inserted)
        {
            merged.AddRange(visibleKeys);
        }

        return merged.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
