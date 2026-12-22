using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.State;

/// <summary>
/// Values that Stateful store processors and <c>store.set</c> keep between requests.
/// Held in memory for fast template reads, and written through to SQLite in the background so they survive restarts.
/// </summary>
public sealed partial class StateStore(TimeProvider time)
{
    private readonly ConcurrentDictionary<(string Scope, string Store, string Key), Entry> _entries = new();
    private readonly Channel<Change> _changes = Channel.CreateUnbounded<Change>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _gate = new();

    // One writer at a time: a request with an open transaction holds this until it commits or rolls back,
    // so nothing else can change the store underneath it.
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private StoreTransaction? _holder;
    private DateTime _heldSince;

    // Bumped on every change, so a snapshot is built once per change instead of once per template render.
    private long _version;
    private readonly ConcurrentDictionary<Guid, (long Version, DateTime BuiltAt, IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonObject>> Values)> _snapshots = new();

    /// <summary>Most snapshots kept (one per flow that read the store); the oldest are dropped past this.</summary>
    private const int MaxCachedSnapshots = 500;

    /// <summary>How long a request waits for another request's transaction before giving up.</summary>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

    /// <summary>A transaction holding the store longer than this (e.g. a paused debug session) loses its lock.</summary>
    public static readonly TimeSpan MaxLockHold = TimeSpan.FromSeconds(60);

    private sealed class Entry
    {
        public JsonObject Data { get; set; } = [];
        public DateTime UpdatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }

    internal abstract record Change;
    internal sealed record Upsert(string Scope, string Store, string Key, string Data, DateTime UpdatedAt, DateTime? ExpiresAt) : Change;
    internal sealed record Remove(string Scope, string? Store, string? Key) : Change;

    internal ChannelReader<Change> Changes => _changes.Reader;

    public async Task LoadAsync(IDbContextFactory<DevEchoDbContext> factory, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        foreach (var row in await db.StoreEntries.AsNoTracking().ToListAsync(cancellationToken))
        {
            JsonObject data;
            try
            {
                data = JsonNode.Parse(row.Data, documentOptions: new System.Text.Json.JsonDocumentOptions { MaxDepth = MaxValueDepth }) as JsonObject ?? [];
            }
            catch (System.Text.Json.JsonException)
            {
                // One unreadable row shouldn't stop the server starting: it loads empty, and the next write replaces it.
                data = [];
            }

            _entries[(row.Scope, row.StoreName, row.Key)] = new Entry
            {
                Data = data,
                UpdatedAt = row.UpdatedAt,
                ExpiresAt = row.ExpiresAt,
            };
        }
    }

    /// <summary>The scope a write from this flow goes to: the flow's own store of that name if it has one, else the shared one.</summary>
    public string ScopeFor(Guid flowId, string storeName)
    {
        var flowScope = flowId.ToString();
        return _entries.Keys.Any(k => k.Scope == flowScope && k.Store == storeName) ? flowScope : StoreEntry.AllFlows;
    }

    /// <summary>
    /// Every store this flow can read, by name then key. Flow stores hide shared stores of the same name.
    /// The result is shared between callers until the store changes, so treat it as read-only.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonObject>> Snapshot(Guid flowId)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var version = Interlocked.Read(ref _version);
        if (_snapshots.TryGetValue(flowId, out var cached) && cached.Version == version && !ExpiredSince(cached.BuiltAt, now))
        {
            return cached.Values;
        }

        var built = BuildSnapshot(flowId, now);
        if (_snapshots.Count >= MaxCachedSnapshots)
        {
            _snapshots.Clear();
        }

        _snapshots[flowId] = (version, now, built);
        return built;
    }

    /// <summary>True when some key expired between <paramref name="since"/> and <paramref name="now"/>, so a snapshot built then is stale.</summary>
    private bool ExpiredSince(DateTime since, DateTime now)
    {
        foreach (var entry in _entries.Values)
        {
            if (entry.ExpiresAt is { } expires && expires > since && expires <= now)
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonObject>> BuildSnapshot(Guid flowId, DateTime now)
    {
        var flowScope = flowId.ToString();
        var result = new Dictionary<string, Dictionary<string, JsonObject>>(StringComparer.Ordinal);
        var flowStores = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ((scope, storeName, key), entry) in _entries)
        {
            if (entry.ExpiresAt is { } expires && expires <= now)
            {
                continue;
            }

            if (scope != flowScope && scope != StoreEntry.AllFlows)
            {
                continue;
            }

            if (scope == flowScope && flowStores.Add(storeName))
            {
                result[storeName] = new Dictionary<string, JsonObject>(StringComparer.Ordinal); // drop shared values of the same name
            }
            else if (scope == StoreEntry.AllFlows && flowStores.Contains(storeName))
            {
                continue;
            }

            if (!result.TryGetValue(storeName, out var byKey))
            {
                result[storeName] = byKey = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            }

            lock (_gate)
            {
                byKey[key] = (JsonObject)entry.Data.DeepClone();
            }
        }

        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, JsonObject>)kv.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Changes one key's fields straight away, waiting while another request's transaction holds the store.
    /// <paramref name="ttl"/> null keeps the current expiry (or none for a new key).
    /// </summary>
    /// <remarks>Blocks the calling thread while it waits; processors use <see cref="UpdateAsync"/>. This is for <c>store.set</c> inside a template.</remarks>
    public JsonObject Update(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry = false)
    {
        var deadline = DateTime.UtcNow + LockWait;
        while (!_writeLock.Wait(TimeSpan.FromMilliseconds(100)))
        {
            ExpireStaleLock();
            if (DateTime.UtcNow > deadline)
            {
                throw new StoreLockedException();
            }
        }

        try
        {
            return Apply(scope, storeName, key, change, ttl, clearExpiry);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Like <see cref="Update"/>, but waits for the lock without holding a thread.</summary>
    public async Task<JsonObject> UpdateAsync(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry, CancellationToken cancellationToken)
    {
        await WaitForWriteLockAsync(cancellationToken);

        try
        {
            return Apply(scope, storeName, key, change, ttl, clearExpiry);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Takes the write lock without holding a thread, or throws after <see cref="LockWait"/>. The caller releases it.</summary>
    private async Task WaitForWriteLockAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + LockWait;
        while (!await _writeLock.WaitAsync(TimeSpan.FromMilliseconds(100), cancellationToken))
        {
            ExpireStaleLock();
            if (DateTime.UtcNow > deadline)
            {
                throw new StoreLockedException();
            }
        }
    }

    /// <summary>Takes the store's write lock for a transaction.</summary>
    internal async Task AcquireAsync(StoreTransaction transaction, CancellationToken cancellationToken)
    {
        await WaitForWriteLockAsync(cancellationToken);

        lock (_gate)
        {
            _holder = transaction;
            _heldSince = DateTime.UtcNow;
        }
    }

    internal bool Holds(StoreTransaction transaction)
    {
        lock (_gate)
        {
            return ReferenceEquals(_holder, transaction);
        }
    }

    internal void Release(StoreTransaction transaction)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_holder, transaction))
            {
                return;
            }

            _holder = null;
        }

        _writeLock.Release();
    }

    private void ExpireStaleLock()
    {
        StoreTransaction? stale;
        lock (_gate)
        {
            stale = _holder is not null && DateTime.UtcNow - _heldSince > MaxLockHold ? _holder : null;
        }

        if (stale is not null)
        {
            Release(stale);
        }
    }

    /// <summary>Applies a change; the caller holds the write lock. Nothing changes if the change (or saving it) fails.</summary>
    internal JsonObject Apply(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry) =>
        ApplyAll([(scope, storeName, key, change, ttl, clearExpiry)]).Single();

    /// <summary>
    /// Applies changes in order, all or nothing: each is worked out on a copy, and only when every one succeeded (and
    /// can be saved) do they replace the live values. The caller holds the write lock.
    /// </summary>
    internal IReadOnlyList<JsonObject> ApplyAll(IReadOnlyList<(string Scope, string Store, string Key, Action<JsonObject> Change, TimeSpan? Ttl, bool ClearExpiry)> changes)
    {
        var now = time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            var working = new Dictionary<(string, string, string), Entry>();
            var results = new List<JsonObject>(changes.Count);
            foreach (var (scope, storeName, key, change, ttl, clearExpiry) in changes)
            {
                var id = (scope, storeName, key);
                if (!working.TryGetValue(id, out var entry))
                {
                    entry = _entries.TryGetValue(id, out var live)
                        ? new Entry { Data = (JsonObject)live.Data.DeepClone(), UpdatedAt = live.UpdatedAt, ExpiresAt = live.ExpiresAt }
                        : new Entry();
                    if (entry.ExpiresAt is { } expires && expires <= now)
                    {
                        // An expired key starts again from nothing, without the old expiry (or it would be born expired).
                        entry = new Entry();
                    }

                    working[id] = entry;
                }

                change(entry.Data);
                entry.UpdatedAt = now;
                if (ttl is { } t)
                {
                    entry.ExpiresAt = now + t;
                }
                else if (clearExpiry)
                {
                    entry.ExpiresAt = null;
                }

                results.Add((JsonObject)entry.Data.DeepClone());
            }

            // Serialise first: a value JSON can't hold (NaN, infinity) fails here, before anything changed.
            var upserts = working.Select(w => new Upsert(w.Key.Item1, w.Key.Item2, w.Key.Item3, w.Value.Data.ToJsonString(), now, w.Value.ExpiresAt)).ToList();
            foreach (var (id, entry) in working)
            {
                _entries[id] = entry;
            }

            foreach (var upsert in upserts)
            {
                _changes.Writer.TryWrite(upsert);
            }

            Interlocked.Increment(ref _version);
            return results;
        }
    }

    /// <summary>One key's current fields, or null when it doesn't exist or has expired.</summary>
    public JsonObject? Read(string scope, string storeName, string key)
    {
        var now = time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            return _entries.TryGetValue((scope, storeName, key), out var entry) && (entry.ExpiresAt is null || entry.ExpiresAt > now)
                ? (JsonObject)entry.Data.DeepClone()
                : null;
        }
    }

    /// <summary>All values, for the admin UI.</summary>
    public IReadOnlyList<StoreEntryView> List(string? storeName = null)
    {
        var now = time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            return _entries
                .Where(e => (storeName is null || e.Key.Store == storeName) && (e.Value.ExpiresAt is null || e.Value.ExpiresAt > now))
                .OrderBy(e => e.Key.Store).ThenBy(e => e.Key.Scope).ThenBy(e => e.Key.Key)
                .Select(e => new StoreEntryView(e.Key.Scope, e.Key.Store, e.Key.Key, (JsonObject)e.Value.Data.DeepClone(), e.Value.UpdatedAt, e.Value.ExpiresAt))
                .ToList();
        }
    }

    /// <summary>
    /// Clears a store (or every store when <paramref name="storeName"/> is null) in a scope, or in all scopes when scope is null.
    /// Doesn't wait for an open transaction, so it always succeeds (deleting a flow uses it); <see cref="ClearAsync"/> does.
    /// </summary>
    public int Clear(string? scope, string? storeName)
    {
        var removed = 0;
        lock (_gate)
        {
            foreach (var key in _entries.Keys.Where(k => (scope is null || k.Scope == scope) && (storeName is null || k.Store == storeName)).ToList())
            {
                if (_entries.TryRemove(key, out _))
                {
                    removed++;
                    _changes.Writer.TryWrite(new Remove(key.Scope, key.Store, key.Key));
                }
            }

            Interlocked.Increment(ref _version);
        }

        return removed;
    }

    /// <summary>Forgets expired keys in memory and in the database.</summary>
    public async Task<int> RemoveExpiredAsync(IDbContextFactory<DevEchoDbContext> factory, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            foreach (var pair in _entries)
            {
                // Only the entry we saw: a write that just replaced it with a fresh value is kept.
                if (pair.Value.ExpiresAt is { } expires && expires <= now)
                {
                    ((ICollection<KeyValuePair<(string, string, string), Entry>>)_entries).Remove(pair);
                }
            }

            Interlocked.Increment(ref _version);
        }

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.StoreEntries.Where(e => e.ExpiresAt != null && e.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Another request's transaction held the store for longer than <see cref="StateStore.LockWait"/>.</summary>
public sealed class StoreLockedException() : Processing.ProcessorException("The store is locked by another request's transaction. Try again.");

public sealed record StoreEntryView(string Scope, string StoreName, string Key, JsonObject Data, DateTime UpdatedAt, DateTime? ExpiresAt);

/// <summary>Writes store changes to SQLite in the order they happened.</summary>
public sealed class StateStoreWriterService(StateStore store, IDbContextFactory<DevEchoDbContext> factory, ILogger<StateStoreWriterService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<StateStore.Change>();
        try
        {
            while (await store.Changes.WaitToReadAsync(stoppingToken))
            {
                while (batch.Count < 500 && store.Changes.TryRead(out var change))
                {
                    batch.Add(change);
                }

                // Not cancelled by shutdown: changes already taken are saved.
                await SaveAsync(batch);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: save what is still queued, so the last changes survive the restart.
            while (store.Changes.TryRead(out var change))
            {
                batch.Add(change);
            }

            await SaveAsync(batch);
        }
    }

    private async Task SaveAsync(List<StateStore.Change> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        using var activity = DevEchoTelemetry.StartRoot("store write");
        activity?.SetTag(DevEchoTelemetry.BatchSize, batch.Count);
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            foreach (var group in Coalesce(batch))
            {
                switch (group)
                {
                    case StateStore.Upsert u:
                        var row = await db.StoreEntries.FirstOrDefaultAsync(e => e.Scope == u.Scope && e.StoreName == u.Store && e.Key == u.Key);
                        if (row is null)
                        {
                            row = new StoreEntry { Scope = u.Scope, StoreName = u.Store, Key = u.Key };
                            db.StoreEntries.Add(row);
                        }

                        row.Data = u.Data;
                        row.UpdatedAt = u.UpdatedAt;
                        row.ExpiresAt = u.ExpiresAt;
                        await db.SaveChangesAsync();
                        break;
                    case StateStore.Remove r:
                        await db.StoreEntries
                            .Where(e => e.Scope == r.Scope && (r.Store == null || e.StoreName == r.Store) && (r.Key == null || e.Key == r.Key))
                            .ExecuteDeleteAsync();
                        db.ChangeTracker.Clear();
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            activity.Fail(ex);
            logger.LogWarning(ex, "Could not save {Count} store change(s)", batch.Count);
        }
        finally
        {
            batch.Clear();
        }
    }

    /// <summary>Keeps only the last upsert of each key between removes, so a hot counter is written once per batch.</summary>
    private static IEnumerable<StateStore.Change> Coalesce(List<StateStore.Change> batch)
    {
        var result = new List<StateStore.Change>();
        var latest = new Dictionary<(string, string, string), int>();
        foreach (var change in batch)
        {
            if (change is StateStore.Upsert u)
            {
                if (latest.TryGetValue((u.Scope, u.Store, u.Key), out var index))
                {
                    result[index] = u;
                }
                else
                {
                    latest[(u.Scope, u.Store, u.Key)] = result.Count;
                    result.Add(u);
                }
            }
            else
            {
                latest.Clear(); // a remove must stay between the upserts around it
                result.Add(change);
            }
        }

        return result;
    }
}

/// <summary>How an open store transaction ends if no Store transaction step commits or rolls it back.</summary>
public enum TransactionEnd
{
    Commit,
    Rollback,

    /// <summary>Commit, unless a processor failed, a fault fired or the response is a 5xx.</summary>
    CommitUnlessFailed,
}

/// <summary>
/// A request's view of the Stateful store. Without a transaction, changes are saved straight away.
/// After a Store transaction step begins one, changes are held until a later step commits or rolls back,
/// or the request ends (see <see cref="TransactionEnd"/>). Reads during the request see its own changes.
/// </summary>
public sealed class StoreTransaction(StateStore store, bool dryRun = false)
{
    private readonly List<(string Scope, string Store, string Key, Action<JsonObject> Change, TimeSpan? Ttl, bool ClearExpiry)> _changes = [];
    private readonly Dictionary<(string Scope, string Store, string Key), JsonObject> _overlay = [];

    public StateStore Store => store;

    public bool IsOpen { get; private set; }

    public TransactionEnd End { get; private set; }

    public int PendingChanges => _changes.Count;

    /// <summary>When true (template helper previews), changes are only ever held here and never reach the store.</summary>
    public bool DryRun => dryRun;

    /// <summary>
    /// Opens a transaction: takes the store's lock (waiting for any other transaction), so from here until commit or
    /// roll back the store reads fresh and no other request can change it.
    /// </summary>
    public async Task BeginAsync(TransactionEnd end, CancellationToken cancellationToken)
    {
        if (IsOpen)
        {
            throw new Processing.ProcessorException("A store transaction is already open. Commit or roll it back first.");
        }

        if (!dryRun)
        {
            await store.AcquireAsync(this, cancellationToken);
        }

        IsOpen = true;
        End = end;
    }

    /// <summary>Changes a key: straight away without a transaction, or held until commit inside one. Blocks while waiting for the lock (store.set).</summary>
    public void Update(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry = false)
    {
        if (!IsOpen && !dryRun)
        {
            store.Update(scope, storeName, key, change, ttl, clearExpiry);
            return;
        }

        Hold(scope, storeName, key, change, ttl, clearExpiry);
    }

    /// <summary>Like <see cref="Update"/>, but waits for another request's transaction without holding a thread.</summary>
    public async Task UpdateAsync(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry, CancellationToken cancellationToken)
    {
        if (!IsOpen && !dryRun)
        {
            await store.UpdateAsync(scope, storeName, key, change, ttl, clearExpiry, cancellationToken);
            return;
        }

        Hold(scope, storeName, key, change, ttl, clearExpiry);
    }

    private void Hold(string scope, string storeName, string key, Action<JsonObject> change, TimeSpan? ttl, bool clearExpiry)
    {
        // Worked out on a copy first, so a change that fails leaves this request's view as it was.
        var current = _overlay.TryGetValue((scope, storeName, key), out var held)
            ? held
            : store.Read(scope, storeName, key) ?? [];
        var working = (JsonObject)current.DeepClone();
        change(working);
        _overlay[(scope, storeName, key)] = working;
        _changes.Add((scope, storeName, key, change, ttl, clearExpiry));
    }

    /// <summary>The stores this flow can read, with this request's uncommitted changes on top.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonObject>> Snapshot(Guid flowId)
    {
        var snapshot = store.Snapshot(flowId);
        if (_overlay.Count == 0)
        {
            return snapshot;
        }

        var merged = snapshot.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(e => e.Key, e => e.Value), StringComparer.Ordinal);
        var flowScope = flowId.ToString();
        foreach (var ((scope, storeName, key), data) in _overlay)
        {
            if (scope != flowScope && scope != StoreEntry.AllFlows)
            {
                continue;
            }

            if (!merged.TryGetValue(storeName, out var byKey))
            {
                merged[storeName] = byKey = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            }

            byKey[key] = (JsonObject)data.DeepClone();
        }

        return merged.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, JsonObject>)kv.Value, StringComparer.Ordinal);
    }

    /// <summary>Saves the held changes, replaying each one so other requests' changes (such as increments) add up. Returns how many.</summary>
    public int Commit()
    {
        if (dryRun)
        {
            var held = _changes.Count;
            Discard();
            return held;
        }

        if (!store.Holds(this))
        {
            var lost = _changes.Count;
            Discard();
            throw new Processing.ProcessorException(
                $"The store transaction was open for over {StateStore.MaxLockHold.TotalSeconds:0} s and lost its lock, so its {lost} change(s) were rolled back.");
        }

        var count = _changes.Count;
        try
        {
            // All or nothing: if one change fails, none is saved, and the lock is still given back.
            store.ApplyAll(_changes);
        }
        finally
        {
            Discard();
        }

        return count;
    }

    /// <summary>Throws the held changes away. Returns how many.</summary>
    public int Rollback()
    {
        var count = _changes.Count;
        Discard();
        return count;
    }

    private void Discard()
    {
        _changes.Clear();
        _overlay.Clear();
        if (IsOpen && !dryRun)
        {
            store.Release(this);
        }

        IsOpen = false;
    }
}
