namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// Problems found in a flow, keyed by field path such as <c>branches[0].processors[2].url</c> or
/// <c>branches[0].processors[2].actions[1].field</c>. The admin UI shows each message under its field.
/// </summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public int Count => _errors.Count;

    public bool IsEmpty => _errors.Count == 0;

    public IEnumerable<string> Paths => _errors.Keys;

    public bool Has(string path) => _errors.ContainsKey(path);

    /// <summary>Adds a message for a path. The same message is only kept once.</summary>
    public void Add(string path, string message)
    {
        if (!_errors.TryGetValue(path, out var messages))
        {
            _errors[path] = messages = [];
        }

        if (!messages.Contains(message))
        {
            messages.Add(message);
        }
    }

    public void AddRange(string path, IEnumerable<string> messages)
    {
        foreach (var message in messages)
        {
            Add(path, message);
        }
    }

    /// <summary>Adds a message only when the path has none yet, so the first (most basic) problem wins.</summary>
    public bool TryAdd(string path, string message)
    {
        if (Has(path))
        {
            return false;
        }

        Add(path, message);
        return true;
    }

    public Dictionary<string, string[]> ToDictionary() =>
        _errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);

    /// <summary>A one-line summary for the top of the form, e.g. "3 fields need fixing."; null when there is nothing wrong.</summary>
    public string? Summary() => Summarize(_errors.Count);

    public static string? Summarize(int count) => count switch
    {
        0 => null,
        1 => "1 field needs fixing.",
        _ => $"{count} fields need fixing.",
    };
}
