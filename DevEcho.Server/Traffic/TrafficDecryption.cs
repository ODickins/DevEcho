namespace DevEcho.Server.Traffic;

/// <summary>
/// Whether we decrypt HTTPS right now. Off at every start; the Traffic page turns it on for a number of minutes and it
/// turns itself off when they run out. When it goes off, decrypted connections close once their current request ends,
/// so apps reconnect and are passed through untouched from then on. When it goes on, tunnels we were passing through
/// close, so apps reconnect and are decrypted.
/// </summary>
public sealed class TrafficDecryption(TimeProvider timeProvider) : IDisposable
{
    private readonly Lock _lock = new();
    private DateTimeOffset? _until;
    private ITimer? _timer;
    private CancellationTokenSource _off = CreateCancelled();
    private CancellationTokenSource _on = new();

    public DateTimeOffset? Until
    {
        get
        {
            lock (_lock)
            {
                return _until is { } until && until > timeProvider.GetUtcNow() ? until : null;
            }
        }
    }

    public bool IsOn => Until is not null;

    /// <summary>Cancelled when decryption goes off. Decrypted connections watch it while they wait for the next request.</summary>
    public CancellationToken OffToken
    {
        get
        {
            lock (_lock)
            {
                return _off.Token;
            }
        }
    }

    /// <summary>Cancelled when decryption goes on. Passed-through tunnels watch it and close, so the app reconnects.</summary>
    public CancellationToken OnToken
    {
        get
        {
            lock (_lock)
            {
                return _on.Token;
            }
        }
    }

    public DateTimeOffset Start(TimeSpan duration)
    {
        CancellationTokenSource? on = null;
        DateTimeOffset until;
        lock (_lock)
        {
            until = timeProvider.GetUtcNow() + duration;
            _until = until;
            if (_off.IsCancellationRequested)
            {
                // Going from off to on (not just changing the end time).
                _off.Dispose();
                _off = new CancellationTokenSource();
                on = _on;
                _on = new CancellationTokenSource();
            }

            _timer?.Dispose();
            _timer = timeProvider.CreateTimer(_ => Expire(until), null, duration, Timeout.InfiniteTimeSpan);
        }

        // Outside the lock: cancelling runs the tunnels' callbacks. The old source isn't disposed, because tunnels
        // may still hold linked tokens made from it.
        on?.Cancel();
        return until;
    }

    public void Stop() => Stop(expected: null);

    /// <summary>
    /// Turns decryption off. With <paramref name="expected"/>, only if the end time is still that one: the check and
    /// the stop happen under one lock, so a Start that lands while a timer fires is never switched off by it.
    /// </summary>
    private void Stop(DateTimeOffset? expected)
    {
        CancellationTokenSource off;
        lock (_lock)
        {
            if (expected is not null && _until != expected)
            {
                // A later Start moved the end; this timer belongs to the old one.
                return;
            }

            _until = null;
            _timer?.Dispose();
            _timer = null;
            off = _off;
        }

        off.Cancel();
    }

    private void Expire(DateTimeOffset until) => Stop(until);

    public void Dispose()
    {
        _timer?.Dispose();
        _off.Dispose();
        _on.Dispose();
    }

    private static CancellationTokenSource CreateCancelled()
    {
        var source = new CancellationTokenSource();
        source.Cancel();
        return source;
    }
}
