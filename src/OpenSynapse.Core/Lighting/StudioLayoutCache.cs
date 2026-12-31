namespace OpenSynapse.Core.Lighting;

// Keep only the last few decoded inputs, never device identity or canvas objects.
internal sealed class StudioLayoutCache<T>(Func<string, int, T> parse)
{
    private const int Capacity = 8;
    private const int MaxCharacters = 512 * 1024;
    private readonly LinkedList<(string Text, int Edition, Lazy<T> Layout)> _recent = new();

    internal T Get(string text, int edition = 0)
    {
        if (text.Length > MaxCharacters) return parse(text, edition);

        LinkedListNode<(string Text, int Edition, Lazy<T> Layout)>? node;
        lock (_recent)
        {
            node = _recent.First;
            while (node is not null && (node.Value.Edition != edition || node.Value.Text != text))
                node = node.Next;
            if (node is null)
            {
                node = _recent.AddFirst((text, edition, new Lazy<T>(() => parse(text, edition))));
                if (_recent.Count > Capacity) _recent.RemoveLast();
            }
            else
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }
        }

        try { return node.Value.Layout.Value; }
        catch
        {
            lock (_recent)
                if (node.List is not null) _recent.Remove(node);
            throw;
        }
    }
}
