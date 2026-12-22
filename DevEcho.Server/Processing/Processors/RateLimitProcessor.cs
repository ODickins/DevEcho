using System.Collections.Concurrent;

namespace DevEcho.Server.Processing.Processors;

public sealed class RateLimitSettings
{
    public string Key { get; set; } = "{{ request.headers[\"x-apikey\"] ?? request.remote_ip }}";
    public int Limit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
    public string? Body { get; set; }
    public bool AddHeaders { get; set; } = true;
}

/// <summary>Answers 429 once a caller has made more than N requests in a time window.</summary>
public sealed class RateLimitProcessor(ScribanRenderer renderer, TimeProvider time) : Processor<RateLimitSettings>, IResettableStep
{
    public const string TypeName = "rate-limit";
    private readonly ConcurrentDictionary<string, (DateTime WindowStart, int Count, TimeSpan Window)> _windows = new();
    private long _nextSweepTicks;

    /// <summary>Most callers tracked at once; past this the oldest windows are forgotten.</summary>
    private const int MaxTracked = 100_000;

    public override string Type => TypeName;
    public override string Name => "Rate limit";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Returns 429 after N requests in a time window, per key such as an API key.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.ScribanLine("key", "Count requests per", "{{ request.headers[\"x-apikey\"] ?? request.remote_ip }}", "Scriban. Each distinct value gets its own count."),
        Field.Number("limit", "Requests allowed", 10, 1, 1000000),
        Field.Number("windowSeconds", "Per window (seconds)", 60, 1, 86400),
        Field.Template("body", "Body when limited", "{ \"error\": \"Too many requests\", \"retryAfter\": {{ vars.rate_limit.retry_after }} }"),
        Field.Switch("addHeaders", "Add X-RateLimit-* and Retry-After headers", true),
    ];

    /// <summary>Forgets every caller's count.</summary>
    public void Reset() => _windows.Clear();

    protected override Task ExecuteAsync(ProcessorContext context, RateLimitSettings settings, CancellationToken cancellationToken)
    {
        var key = renderer.Render(settings.Key, context).Trim();
        var limit = Math.Max(1, settings.Limit);
        var window = TimeSpan.FromSeconds(Math.Max(1, settings.WindowSeconds));
        var now = time.GetUtcNow().UtcDateTime;
        var id = $"{context.Flow.Id}/{context.Branch?.Order}/{context.StepIndex}/{key}";

        (DateTime WindowStart, int Count, TimeSpan Window) Next((DateTime WindowStart, int Count, TimeSpan Window) current) =>
            now - current.WindowStart >= window ? (now, 1, window) : (current.WindowStart, current.Count + 1, window);
        var (start, count, _) = context.Mode == RunMode.Preview
            ? (_windows.TryGetValue(id, out var seen) ? Next(seen) : (now, 1, window))
            : _windows.AddOrUpdate(id, _ => (now, 1, window), (_, current) => Next(current));
        Sweep(now);

        var remaining = Math.Max(0, limit - count);
        var retryAfter = Math.Max(1, (int)Math.Ceiling((start + window - now).TotalSeconds));
        context.Variables["rate_limit"] = new Scriban.Runtime.ScriptObject
        {
            ["key"] = key, ["count"] = count, ["limit"] = limit, ["remaining"] = remaining, ["retry_after"] = retryAfter,
        };

        if (settings.AddHeaders)
        {
            context.Response.Headers["X-RateLimit-Limit"] = limit.ToString();
            context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString();
        }

        if (count <= limit)
        {
            context.StepNote = $"Request {count} of {limit} for '{key}' in this window";
            return Task.CompletedTask;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (settings.AddHeaders)
        {
            context.Response.Headers["Retry-After"] = retryAfter.ToString();
        }

        if (!string.IsNullOrWhiteSpace(settings.Body))
        {
            context.Response.SetBody(renderer.Render(settings.Body, context));
            context.Response.ContentType = "application/json; charset=utf-8";
        }

        context.Stop($"Rate limited: request {count} for '{key}', limit {limit} per {window.TotalSeconds:0} s");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Once a minute, forgets windows that have ended (each by its own length, so a long window isn't cut short by a
    /// short one). If there are still too many (callers sending a new key each time), the oldest go first.
    /// </summary>
    private void Sweep(DateTime now)
    {
        var next = Interlocked.Read(ref _nextSweepTicks);
        if (now.Ticks < next && _windows.Count <= MaxTracked)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _nextSweepTicks, now.AddMinutes(1).Ticks, next) != next)
        {
            return; // another request is sweeping
        }

        foreach (var pair in _windows)
        {
            if (now - pair.Value.WindowStart >= pair.Value.Window)
            {
                ((ICollection<KeyValuePair<string, (DateTime, int, TimeSpan)>>)_windows).Remove(pair);
            }
        }

        var excess = _windows.Count - (MaxTracked * 9 / 10);
        if (excess > 0)
        {
            foreach (var pair in _windows.OrderBy(p => p.Value.WindowStart).Take(excess).ToList())
            {
                ((ICollection<KeyValuePair<string, (DateTime, int, TimeSpan)>>)_windows).Remove(pair);
            }
        }
    }
}
