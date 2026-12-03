namespace OpenSynapse.App.Runtime;

internal sealed record OsdNotification(string Tag, string Title, string Body, long ExpiresAt);

internal sealed class OsdNotificationState
{
    internal const int MaximumVisible = 3;
    private readonly List<OsdNotification> _items = [];
    internal IReadOnlyList<OsdNotification> Items => _items;

    internal void Publish(string tag, string title, string body, long now, int durationMilliseconds)
    {
        RemoveExpired(now);
        _items.RemoveAll(item => StringComparer.Ordinal.Equals(item.Tag, tag));
        _items.Insert(0, new(tag, title, body, now + durationMilliseconds));
        if (_items.Count > MaximumVisible) _items.RemoveAt(MaximumVisible);
    }

    internal void RemoveExpired(long now) => _items.RemoveAll(item => item.ExpiresAt <= now);

    internal TimeSpan? Remaining(long now) => _items.Count == 0
        ? null
        : TimeSpan.FromMilliseconds(Math.Max(1, _items.Min(item => item.ExpiresAt) - now));

    internal void Clear() => _items.Clear();
}
