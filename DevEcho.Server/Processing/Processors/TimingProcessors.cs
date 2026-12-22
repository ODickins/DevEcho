using System.Collections.Concurrent;
using System.Globalization;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

/// <summary>Waits for a delay unless the template helper is previewing (previews never wait).</summary>
internal static class TimingWait
{
    public static async Task WaitAsync(ProcessorContext context, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (context.Mode != RunMode.Preview && delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }
    }
}

public sealed class LatencyProfileSettings
{
    public int MinMs { get; set; } = 20;
    public int P50Ms { get; set; } = 120;
    public int P95Ms { get; set; } = 400;
    public int P99Ms { get; set; } = 900;
    public int MaxMs { get; set; } = 3000;
}

/// <summary>Waits a realistic random time: half the calls are under p50, 95% under p95, 99% under p99.</summary>
public sealed class LatencyProfileProcessor : Processor<LatencyProfileSettings>
{
    public const string TypeName = "latency-profile";

    public override string Type => TypeName;
    public override string Name => "Latency profile";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "Waits a realistic random time from p50, p95 and p99 targets, instead of a flat delay.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Number("minMs", "Fastest (ms)", 20, 0, 300_000),
        Field.Number("p50Ms", "p50, the median (ms)", 120, 0, 300_000, "Half the calls are faster than this."),
        Field.Number("p95Ms", "p95 (ms)", 400, 0, 300_000, "95 in 100 calls are faster than this."),
        Field.Number("p99Ms", "p99 (ms)", 900, 0, 300_000, "99 in 100 calls are faster than this."),
        Field.Number("maxMs", "Slowest (ms)", 3000, 0, 300_000),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, LatencyProfileSettings settings, CancellationToken cancellationToken)
    {
        var ms = Sample(settings, Random.Shared.NextDouble());
        context.StepNote = $"Waited {ms:0} ms (p50 {settings.P50Ms}, p95 {settings.P95Ms}, p99 {settings.P99Ms})";
        await TimingWait.WaitAsync(context, TimeSpan.FromMilliseconds(ms), cancellationToken);
    }

    /// <summary>
    /// The delay for a uniform random <paramref name="u"/>: the quantiles are joined smoothly (on a log scale, so most calls
    /// bunch near the median and a few run long, as real latency does).
    /// </summary>
    public static double Sample(LatencyProfileSettings s, double u)
    {
        double[] at = [0, 0.5, 0.95, 0.99, 1];
        double[] ms = [s.MinMs, s.P50Ms, s.P95Ms, s.P99Ms, s.MaxMs];
        for (var i = 1; i < ms.Length; i++)
        {
            ms[i] = Math.Max(ms[i], ms[i - 1]);
        }

        for (var i = 1; i < at.Length; i++)
        {
            if (u > at[i] && i < at.Length - 1)
            {
                continue;
            }

            var t = (u - at[i - 1]) / (at[i] - at[i - 1]);
            var low = Math.Log(ms[i - 1] + 1);
            var high = Math.Log(ms[i] + 1);
            return Math.Clamp(Math.Exp(low + (high - low) * t) - 1, ms[0], ms[^1]);
        }

        return ms[^1];
    }
}

public sealed class ColdStartSettings
{
    public int IdleMinutes { get; set; } = 5;
    public int ColdMs { get; set; } = 3000;
    public int WarmMs { get; set; }
}

/// <summary>The first call after a quiet spell is slow, then calls are fast: mimics serverless or sleeping upstreams.</summary>
public sealed class ColdStartProcessor(TimeProvider time) : Processor<ColdStartSettings>, IResettableStep
{
    public const string TypeName = "cold-start";
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastCall = new();

    public override string Type => TypeName;
    public override string Name => "Cold start";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "The first call after a quiet spell is slow, then calls are fast, like a serverless function waking up.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Number("idleMinutes", "Goes cold after (minutes idle)", 5, 1, 1440),
        Field.Number("coldMs", "Cold call wait (ms)", 3000, 0, 300_000),
        Field.Number("warmMs", "Warm call wait (ms)", 0, 0, 300_000),
    ];

    /// <summary>Every step is cold again.</summary>
    public void Reset() => _lastCall.Clear();

    protected override async Task ExecuteAsync(ProcessorContext context, ColdStartSettings settings, CancellationToken cancellationToken)
    {
        var key = $"{context.Flow.Id:N}/{context.Branch?.Id:N}/{context.StepIndex}";
        var now = time.GetUtcNow();
        var cold = !_lastCall.TryGetValue(key, out var last) || now - last >= TimeSpan.FromMinutes(Math.Max(1, settings.IdleMinutes));
        if (context.Mode != RunMode.Preview)
        {
            _lastCall[key] = now;
        }

        var wait = cold ? settings.ColdMs : settings.WarmMs;
        context.Variables["cold_start"] = new ScriptObject { ["cold"] = cold, ["waited_ms"] = wait };
        context.StepNote = cold ? $"Cold start: waited {wait} ms" : $"Warm: waited {wait} ms";
        await TimingWait.WaitAsync(context, TimeSpan.FromMilliseconds(Math.Clamp(wait, 0, 300_000)), cancellationToken);
    }
}

public sealed class LoadLatencySettings
{
    public int BaseMs { get; set; } = 50;
    public int PerRequestMs { get; set; } = 100;
    public int MaxMs { get; set; } = 30_000;
    public int OverloadAt { get; set; }
}

/// <summary>Gets slower as more requests to the flow run at once, to test timeouts under load.</summary>
public sealed class LoadLatencyProcessor : Processor<LoadLatencySettings>
{
    public const string TypeName = "load-latency";
    private readonly ConcurrentDictionary<Guid, Counter> _inFlight = new();

    public override string Type => TypeName;
    public override string Name => "Load latency";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "Gets slower as more requests to this flow run at once, and can answer 503 when overloaded.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Number("baseMs", "Wait with one request (ms)", 50, 0, 300_000),
        Field.Number("perRequestMs", "Extra per request at once (ms)", 100, 0, 300_000),
        Field.Number("maxMs", "Longest wait (ms)", 30_000, 0, 300_000),
        Field.Number("overloadAt", "Answer 503 from this many at once", 0, 0, 100_000, "0 never answers 503."),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, LoadLatencySettings settings, CancellationToken cancellationToken)
    {
        var counter = _inFlight.GetOrAdd(context.Flow.Id, _ => new Counter());
        var concurrent = context.Mode == RunMode.Preview ? counter.Value + 1 : Interlocked.Increment(ref counter.Value);
        if (context.Mode != RunMode.Preview)
        {
            context.OnCompleted.Add((_, _) => Interlocked.Decrement(ref counter.Value));
        }

        context.Variables["load"] = new ScriptObject { ["concurrent"] = concurrent };
        if (settings.OverloadAt > 0 && concurrent >= settings.OverloadAt)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers["Retry-After"] = "1";
            context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["errorMessage"] = $"Overloaded: {concurrent} requests at once." }));
            context.Stop($"{concurrent} requests at once: overloaded, answered 503");
            return;
        }

        var ms = Math.Min(settings.MaxMs, settings.BaseMs + (long)settings.PerRequestMs * (concurrent - 1));
        context.StepNote = $"{concurrent} request(s) at once: waited {ms} ms";
        await TimingWait.WaitAsync(context, TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, 300_000)), cancellationToken);
    }
}

/// <summary>A request counter for Interlocked.</summary>
public sealed class Counter
{
    public int Value;
}

public sealed class TimeWindowSettings
{
    public string Days { get; set; } = "Mon,Tue,Wed,Thu,Fri,Sat,Sun";
    public string From { get; set; } = "02:00";
    public string To { get; set; } = "03:00";
    public string TimeZone { get; set; } = "UTC";
    public string Then { get; set; } = "respond";
    public int Status { get; set; } = 503;
    public string? Body { get; set; } = "{ \"errorMessage\": \"Down for maintenance\" }";
    public int RetryAfterSeconds { get; set; } = 600;
    public string SaveAs { get; set; } = "window";
}

/// <summary>Acts differently by time of day or day of week, e.g. a maintenance window that answers 503.</summary>
public sealed class TimeWindowProcessor(ScribanRenderer renderer, TimeProvider time) : Processor<TimeWindowSettings>
{
    public const string TypeName = "time-window";
    public static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    public override string Type => TypeName;
    public override string Name => "Time window";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "Acts differently at certain times or days, such as a maintenance window that answers 503.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("days", "Days", "Mon,Tue,Wed,Thu,Fri,Sat,Sun", "Comma separated: Mon, Tue, Wed, Thu, Fri, Sat, Sun. Ranges like Mon-Fri work too.") with { Required = true },
        Field.Text("from", "From (HH:mm)", "02:00") with { Required = true },
        Field.Text("to", "Until (HH:mm)", "03:00", "Earlier than From runs past midnight, e.g. 22:00 until 06:00.") with { Required = true },
        Field.Text("timeZone", "Time zone", "UTC", "An IANA name such as Europe/London or America/New_York.") with { Required = true },
        Field.Select("then", "Inside the window", ["respond=Answer with the status below and stop", "continue=Carry on, save whether we're inside in vars"]),
        Field.Number("status", "Status", 503, 200, 599, visibleWhen: "then=respond"),
        Field.Template("body", "Body", "{ \"errorMessage\": \"Down for maintenance\" }", visibleWhen: "then=respond"),
        Field.Number("retryAfterSeconds", "Retry-After (seconds)", 600, 0, 86_400, "0 leaves the header out.", "then=respond"),
        Field.SaveAs("window", "Later steps and templates read vars.<name>.inside (true or false) and vars.<name>.local_time."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, TimeWindowSettings settings, CancellationToken cancellationToken)
    {
        var zone = FindZone(settings.TimeZone) ?? throw new ProcessorException($"We don't know the time zone {settings.TimeZone}. Use an IANA name such as Europe/London.");
        var now = TimeZoneInfo.ConvertTime(context.FrozenNow ?? time.GetUtcNow(), zone);
        if (!TryTime(settings.From, out var from) || !TryTime(settings.To, out var to))
        {
            throw new ProcessorException("From and Until must be times like 09:30.");
        }

        var days = ParseDays(settings.Days) ?? throw new ProcessorException($"We can't read the days \"{settings.Days}\". Use names like Mon,Wed or Mon-Fri.");
        var inside = IsInside(now, from, to, days);
        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
        {
            ["inside"] = inside, ["local_time"] = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), ["day"] = DayNames[(int)now.DayOfWeek],
        });

        var when = $"{DayNames[(int)now.DayOfWeek]} {now:HH:mm} {settings.TimeZone}";
        if (!inside || settings.Then != "respond")
        {
            context.StepNote = inside ? $"Inside the window ({when})" : $"Outside the window ({when})";
            return Task.CompletedTask;
        }

        context.Response.StatusCode = settings.Status is >= 200 and <= 599 ? settings.Status : 503;
        var body = renderer.Render(settings.Body ?? string.Empty, context);
        var trimmed = body.TrimStart();
        context.Response.ContentType = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? "application/json; charset=utf-8" : "text/plain; charset=utf-8";
        context.Response.SetBody(body);
        if (settings.RetryAfterSeconds > 0)
        {
            context.Response.Headers["Retry-After"] = settings.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        }

        context.Stop($"Inside the window ({when}): answered {context.Response.StatusCode}");
        return Task.CompletedTask;
    }

    /// <summary>A window that ends before it starts runs past midnight; it belongs to the day it started on.</summary>
    public static bool IsInside(DateTimeOffset now, TimeOnly from, TimeOnly to, HashSet<DayOfWeek> days)
    {
        var clock = TimeOnly.FromTimeSpan(now.TimeOfDay);
        if (from <= to)
        {
            return days.Contains(now.DayOfWeek) && clock >= from && clock < to;
        }

        return (days.Contains(now.DayOfWeek) && clock >= from) || (days.Contains(now.AddDays(-1).DayOfWeek) && clock < to);
    }

    public static bool TryTime(string? text, out TimeOnly value) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

    public static TimeZoneInfo? FindZone(string? name)
    {
        var id = string.IsNullOrWhiteSpace(name) ? "UTC" : name.Trim();
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return id.Equals("UTC", StringComparison.OrdinalIgnoreCase) ? TimeZoneInfo.Utc : null;
        }
    }

    /// <summary>"Mon,Wed" or "Mon-Fri" (or both); null when a name isn't a day.</summary>
    public static HashSet<DayOfWeek>? ParseDays(string? text)
    {
        var days = new HashSet<DayOfWeek>();
        foreach (var part in (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            var start = Day(range[0]);
            var end = range.Length == 2 ? Day(range[1]) : start;
            if (start is null || end is null || range.Length > 2)
            {
                return null;
            }

            for (var d = (int)start.Value; ; d = (d + 1) % 7)
            {
                days.Add((DayOfWeek)d);
                if (d == (int)end.Value)
                {
                    break;
                }
            }
        }

        return days.Count == 0 ? null : days;
    }

    private static DayOfWeek? Day(string name)
    {
        var index = Array.FindIndex(DayNames, d => name.StartsWith(d, StringComparison.OrdinalIgnoreCase) && name.Length >= 3);
        return index < 0 ? null : (DayOfWeek)index;
    }
}

public sealed class FreezeClockSettings
{
    public string Mode { get; set; } = "fixed";
    public string At { get; set; } = "2026-02-28T23:59:30Z";
    public string Shift { get; set; } = "1.00:00:00";
}

/// <summary>Pins date.now for the templates after this step, for repeatable tests and date edge cases.</summary>
public sealed class FreezeClockProcessor(ScribanRenderer renderer, TimeProvider time) : Processor<FreezeClockSettings>
{
    public const string TypeName = "freeze-clock";

    public override string Type => TypeName;
    public override string Name => "Freeze clock";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "Pins date.now for the steps after it, or shifts it, for repeatable tests and date edge cases.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("mode", "Clock", ["fixed=Stopped at a moment", "shift=Shifted from now"]),
        Field.ScribanLine("at", "Moment", "2026-02-28T23:59:30Z", "An ISO date and time, e.g. 2028-02-29T12:00:00Z. Scriban allowed, e.g. {{ request.headers[\"x-test-now\"] }}.", "mode=fixed") with { Required = true },
        Field.Text("shift", "Shift by", "1.00:00:00", "days.hours:minutes:seconds; negative goes back, e.g. -7.00:00:00 for a week ago.", "mode=shift") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, FreezeClockSettings settings, CancellationToken cancellationToken)
    {
        DateTimeOffset now;
        if (settings.Mode == "shift")
        {
            if (!TimeSpan.TryParse(settings.Shift?.Trim(), CultureInfo.InvariantCulture, out var shift))
            {
                throw new ProcessorException($"We can't read the shift \"{settings.Shift}\". Use days.hours:minutes:seconds, e.g. -1.00:00:00.");
            }

            now = (context.FrozenNow ?? time.GetUtcNow()) + shift;
        }
        else
        {
            var text = renderer.Render(settings.At ?? string.Empty, context).Trim();
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out now))
            {
                throw new ProcessorException($"We can't read \"{text}\" as a date and time. Use one like 2026-02-28T23:59:30Z.");
            }
        }

        context.FrozenNow = now;
        context.StepNote = $"date.now is {now.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'} for the rest of the branch";
        return Task.CompletedTask;
    }
}
