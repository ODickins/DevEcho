using System.Collections.Concurrent;

namespace DevEcho.Server.Expectations;

/// <summary>One call recorded by an Expectations step.</summary>
public sealed record RecordedCall(
    DateTime At,
    string Method,
    string Path,
    string? Query,
    string RequestId,
    Guid FlowId,
    string FlowName,
    string? Value);

/// <summary>
/// Calls recorded by Expectations steps, by name, so a test can ask "was this called 3 times?".
/// Kept in memory: a restart starts every count from zero, like a fresh mock.
/// </summary>
public sealed class ExpectationLog
{
    /// <summary>Most calls kept per name; older ones drop off, but the count keeps going.</summary>
    public const int MaxCallsKept = 500;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public void Record(string name, RecordedCall call)
    {
        var entry = _entries.GetOrAdd(name, _ => new Entry());
        lock (entry)
        {
            entry.Count++;
            entry.Calls.Enqueue(call);
            while (entry.Calls.Count > MaxCallsKept)
            {
                entry.Calls.Dequeue();
            }
        }
    }

    /// <summary>The total count and the kept calls (oldest first); both filtered to one value when given.</summary>
    public (long Count, IReadOnlyList<RecordedCall> Calls) Get(string name, string? value = null)
    {
        if (!_entries.TryGetValue(name, out var entry))
        {
            return (0, []);
        }

        lock (entry)
        {
            var calls = entry.Calls.ToList();
            return value is null
                ? (entry.Count, calls)
                : (calls.LongCount(c => c.Value == value), calls.Where(c => c.Value == value).ToList());
        }
    }

    public IReadOnlyList<(string Name, long Count, DateTime? Last)> List() =>
        _entries.Select(e =>
        {
            lock (e.Value)
            {
                return (e.Key, e.Value.Count, e.Value.Calls.Count > 0 ? e.Value.Calls.Last().At : (DateTime?)null);
            }
        }).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToList();

    public bool Reset(string name) => _entries.TryRemove(name, out _);

    public int ResetAll()
    {
        var count = _entries.Count;
        _entries.Clear();
        return count;
    }

    private sealed class Entry
    {
        public long Count;
        public Queue<RecordedCall> Calls { get; } = new();
    }
}
