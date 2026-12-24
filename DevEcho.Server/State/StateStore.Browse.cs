using DevEcho.Server.Admin;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Server.State;

/// <summary>What the Stores page needs: looking through stores without copying them, and changing one entry by hand.</summary>
public sealed partial class StateStore
{
    /// <summary>
    /// The deepest value that can be written to the store (System.Text.Json's own limit when it saves one). Reading has to
    /// allow as much: its usual limit of 64 would let one deep value a flow stored break the page, or get lost on restart.
    /// </summary>
    public const int MaxValueDepth = 1000;

    /// <summary>Text for people to read and edit: accents and symbols as they are, not \u escapes.</summary>
    private static readonly JsonSerializerOptions ReadableJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = MaxValueDepth };

    /// <summary>True while a request (or a paused debug run) has a transaction open, so changes wait for it.</summary>
    public bool IsLocked
    {
        get
        {
            lock (_gate)
            {
                return _holder is not null && DateTime.UtcNow - _heldSince <= MaxLockHold;
            }
        }
    }

    /// <summary>Every store with something in it, by name then scope.</summary>
    public IReadOnlyList<StoreSummary> Summaries()
    {
        var now = time.GetUtcNow().UtcDateTime;
        return _entries
            .Where(e => IsLive(e.Value, now))
            .GroupBy(e => (e.Key.Scope, e.Key.Store))
            .Select(g => new StoreSummary(g.Key.Scope, g.Key.Store, g.Count(), g.Max(e => e.Value.UpdatedAt)))
            .OrderBy(s => s.StoreName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.StoreName, StringComparer.Ordinal)
            .ThenBy(s => s.Scope, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// One page of a store's entries in key order. <paramref name="search"/> looks in keys and values;
    /// <paramref name="afterKey"/> is the last key of the page before; or ask for a <paramref name="page"/> by number.
    /// </summary>
    public StoreEntryPage Page(string scope, string storeName, string? search, string? afterKey, int? page, int take)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var matches = _entries
            .Where(e => e.Key.Scope == scope && e.Key.Store == storeName && IsLive(e.Value, now))
            .Where(e => string.IsNullOrEmpty(search)
                || e.Key.Key.Contains(search, StringComparison.OrdinalIgnoreCase)
                || TextOf(e.Value).Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Key.Key, StringComparer.Ordinal)
            .ToList();

        var rest = afterKey is null ? matches : matches.Where(e => string.CompareOrdinal(e.Key.Key, afterKey) > 0).ToList();
        var (shownPage, skip) = PageNumbers.Locate(page, rest.Count, take);
        var items = rest.Skip(skip).Take(take).Select(e => View(e.Key.Key, e.Value)).ToList();
        return new StoreEntryPage(items, matches.Count, rest.Count > skip + items.Count ? items[^1].Key : null, shownPage);
    }

    /// <summary>One entry with its whole value as text, or null when it doesn't exist or has expired.</summary>
    public StoreEntryText? Find(string scope, string storeName, string key) =>
        _entries.TryGetValue((scope, storeName, key), out var entry) && IsLive(entry, time.GetUtcNow().UtcDateTime)
            ? View(key, entry)
            : null;

    /// <summary>
    /// Replaces one entry's whole value, waiting for any open transaction first. Null <paramref name="ttl"/> keeps the
    /// current expiry unless <paramref name="clearExpiry"/> is set.
    /// </summary>
    /// <param name="expected">What must be there now for the change to go ahead, so an edit never silently undoes one made since.</param>
    /// <exception cref="StoreLockedException">A transaction held the store for too long.</exception>
    public async Task<StoreEditResult> ReplaceAsync(string scope, string storeName, string key, JsonObject data, TimeSpan? ttl, bool clearExpiry,
        ExpectedEntry expected, CancellationToken cancellationToken)
    {
        await WaitForWriteLockAsync(cancellationToken);
        try
        {
            lock (_gate)
            {
                var current = Find(scope, storeName, key);
                if (expected.MustBeNew && current is not null)
                {
                    return new StoreEditResult(StoreEditOutcome.AlreadyExists, current);
                }

                if (expected.UpdatedAt is { } updatedAt && current?.UpdatedAt != updatedAt)
                {
                    return new StoreEditResult(current is null ? StoreEditOutcome.Gone : StoreEditOutcome.Changed, current);
                }

                Apply(scope, storeName, key, fields =>
                {
                    fields.Clear();
                    foreach (var (name, value) in data)
                    {
                        fields[name] = value?.DeepClone();
                    }
                }, ttl, clearExpiry);
                return new StoreEditResult(StoreEditOutcome.Saved, Find(scope, storeName, key));
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Deletes one entry, waiting for any open transaction first. False when it wasn't there.</summary>
    public async Task<bool> RemoveAsync(string scope, string storeName, string key, CancellationToken cancellationToken)
    {
        await WaitForWriteLockAsync(cancellationToken);
        try
        {
            lock (_gate)
            {
                if (!_entries.TryRemove((scope, storeName, key), out var removed))
                {
                    return false;
                }

                _changes.Writer.TryWrite(new Remove(scope, storeName, key));
                Interlocked.Increment(ref _version);
                return IsLive(removed, time.GetUtcNow().UtcDateTime);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Like <see cref="Clear"/>, but waits for any open transaction first.</summary>
    public async Task<int> ClearAsync(string? scope, string? storeName, CancellationToken cancellationToken)
    {
        await WaitForWriteLockAsync(cancellationToken);
        try
        {
            return Clear(scope, storeName);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static bool IsLive(Entry entry, DateTime now) => entry.ExpiresAt is null || entry.ExpiresAt > now;

    private StoreEntryText View(string key, Entry entry) => new(key, TextOf(entry), entry.UpdatedAt, entry.ExpiresAt);

    // Locked one entry at a time, so searching a big store doesn't hold up the requests using it.
    private string TextOf(Entry entry)
    {
        lock (_gate)
        {
            return entry.Data.ToJsonString(ReadableJson);
        }
    }
}

public sealed record StoreSummary(string Scope, string StoreName, int Count, DateTime UpdatedAt);

/// <param name="Json">The entry's fields as JSON text, exactly as stored (so large numbers keep every digit).</param>
public sealed record StoreEntryText(string Key, string Json, DateTime UpdatedAt, DateTime? ExpiresAt);

/// <param name="Total">How many entries match, on every page.</param>
/// <param name="NextAfterKey">Ask for the next page with this; null on the last one.</param>
/// <param name="Page">The page these are from, when a page number was asked for: the last one when that is past the end.</param>
public sealed record StoreEntryPage(IReadOnlyList<StoreEntryText> Items, int Total, string? NextAfterKey, int? Page = null);

/// <param name="MustBeNew">Only add: refuse when the key is taken.</param>
/// <param name="UpdatedAt">Only change the version that was last updated at this time. Null changes any.</param>
public readonly record struct ExpectedEntry(bool MustBeNew, DateTime? UpdatedAt);

public enum StoreEditOutcome
{
    Saved,
    AlreadyExists,
    Changed,
    Gone,
}

/// <param name="Current">The entry as it is now.</param>
public sealed record StoreEditResult(StoreEditOutcome Outcome, StoreEntryText? Current);
