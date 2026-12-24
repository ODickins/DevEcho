namespace DevEcho.Server.OpenApi;

/// <summary>
/// Things worked out from a text, such as a parsed spec, kept while they are in use. The least recently used go first,
/// so editing a large spec again and again doesn't fill the memory.
/// </summary>
/// <param name="weigh">How much room something takes, in characters of text.</param>
/// <param name="maxWeight">The most everything may take together; the newest one is always kept.</param>
internal sealed class RecentCache<T>(Func<T, long> weigh, long maxWeight)
    where T : class
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Text, T Value)>> _byText = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Text, T Value)> _newestFirst = new();
    private long _weight;

    public T GetOrAdd(string text, Func<string, T> make)
    {
        lock (_lock)
        {
            if (_byText.TryGetValue(text, out var known))
            {
                _newestFirst.Remove(known);
                _newestFirst.AddFirst(known);
                return known.Value.Value;
            }
        }

        // Outside the lock: a big spec takes a moment, and other flows shouldn't wait for it.
        var made = make(text);
        lock (_lock)
        {
            if (_byText.TryGetValue(text, out var raced))
            {
                return raced.Value.Value;
            }

            _byText[text] = _newestFirst.AddFirst((text, made));
            _weight += weigh(made);
            while (_weight > maxWeight && _newestFirst.Count > 1)
            {
                var oldest = _newestFirst.Last!;
                _newestFirst.RemoveLast();
                _byText.Remove(oldest.Value.Text);
                _weight -= weigh(oldest.Value.Value);
            }

            return made;
        }
    }
}
