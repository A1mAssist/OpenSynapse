namespace OpenSynapse.App.Runtime;

internal sealed record OsdNotification(string Tag, string Title, string Body, long ExpiresAt);

internal sealed class OsdNotificationState
{
    internal const int MaximumVisible = 3;
    private readonly List<OsdNotification> _items = [];
    internal IReadOnlyList<OsdNotification> Items => _items;

    internal bool Publish(string tag, string title, string body, long now, int durationMilliseconds)
    {
        var countBeforeCleanup = _items.Count;
        RemoveExpired(now);
        var removedExpired = _items.Count != countBeforeCleanup;
        var previousTop = _items.Count > 0 ? _items[0] : null;
        Remove(tag);
        _items.Insert(0, new(tag, title, body, now + durationMilliseconds));
        if (_items.Count > MaximumVisible) _items.RemoveAt(MaximumVisible);
        return removedExpired || previousTop is null ||
            !StringComparer.Ordinal.Equals(previousTop.Tag, tag) ||
            !StringComparer.Ordinal.Equals(previousTop.Title, title) ||
            !StringComparer.Ordinal.Equals(previousTop.Body, body);
    }

    internal bool Remove(string tag) => _items.RemoveAll(item => StringComparer.Ordinal.Equals(item.Tag, tag)) != 0;

    internal bool RemoveExpired(long now)
    {
        var before = _items.Count;
        _items.RemoveAll(item => item.ExpiresAt <= now);
        return _items.Count != before;
    }

    internal TimeSpan? Remaining(long now) => _items.Count == 0
        ? null
        : TimeSpan.FromMilliseconds(Math.Max(1, _items.Min(item => item.ExpiresAt) - now));

    internal void Clear() => _items.Clear();
}
