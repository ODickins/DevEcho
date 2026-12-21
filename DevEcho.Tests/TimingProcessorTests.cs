using System.Net;
using DevEcho.Server.Processing.Processors;
using Microsoft.AspNetCore.Mvc.Testing;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Timing group: Latency profile, Cold start, Load latency, Time window, Freeze clock, and Fault injection's hang time.</summary>
public sealed class TimingProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public TimingProcessorTests() => _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public void Latency_profile_hits_its_quantiles()
    {
        var s = new LatencyProfileSettings { MinMs = 10, P50Ms = 100, P95Ms = 400, P99Ms = 900, MaxMs = 2000 };
        Assert.Equal(10, LatencyProfileProcessor.Sample(s, 0), 3);
        Assert.Equal(100, LatencyProfileProcessor.Sample(s, 0.5), 3);
        Assert.Equal(400, LatencyProfileProcessor.Sample(s, 0.95), 3);
        Assert.Equal(900, LatencyProfileProcessor.Sample(s, 0.99), 3);
        Assert.Equal(2000, LatencyProfileProcessor.Sample(s, 1), 3);
        var mid = LatencyProfileProcessor.Sample(s, 0.75);
        Assert.InRange(mid, 100, 400);
    }

    [Fact]
    public async Task Latency_profile_waits_within_bounds()
    {
        await _client.CreateFlowAsync(Flow("Lat", "GET", "/lat", CatchAll(Status(),
            Step("latency-profile", new { minMs = 5, p50Ms = 10, p95Ms = 20, p99Ms = 30, maxMs = 40 }),
            Body("ok"))));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("ok", await _client.GetStringAsync("/lat", TestContext.Current.CancellationToken));
        Assert.True(watch.ElapsedMilliseconds >= 4);
    }

    [Fact]
    public async Task Cold_start_is_slow_once_then_warm()
    {
        await _client.CreateFlowAsync(Flow("Cold", "GET", "/cold", CatchAll(Status(),
            Step("cold-start", new { idleMinutes = 5, coldMs = 1, warmMs = 0 }),
            Body("{{ vars.cold_start.cold }}"))));
        Assert.Equal("true", await _client.GetStringAsync("/cold", TestContext.Current.CancellationToken));
        Assert.Equal("false", await _client.GetStringAsync("/cold", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Load_latency_answers_503_when_overloaded()
    {
        await _client.CreateFlowAsync(Flow("Busy", "GET", "/busy", CatchAll(Status(),
            Step("load-latency", new { baseMs = 0, perRequestMs = 0, maxMs = 0, overloadAt = 1 }),
            Body("ok"))));
        var response = await _client.GetAsync("/busy", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("errorMessage", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        await _client.CreateFlowAsync(Flow("Calm", "GET", "/calm", CatchAll(Status(),
            Step("load-latency", new { baseMs = 0, perRequestMs = 0, maxMs = 0, overloadAt = 2 }),
            Body("{{ vars.load.concurrent }}"))));
        Assert.Equal("1", await _client.GetStringAsync("/calm", TestContext.Current.CancellationToken));
        Assert.Equal("1", await _client.GetStringAsync("/calm", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Time_window_answers_inside_and_continues_outside()
    {
        await _client.CreateFlowAsync(Flow("Maint", "GET", "/maint", CatchAll(Status(),
            Step("freeze-clock", new { mode = "fixed", at = "{{ request.query.at }}" }),
            Step("time-window", new { days = "Mon-Fri", from = "02:00", to = "03:00", timeZone = "UTC", then = "respond", status = 503, body = "{ \"errorMessage\": \"Down\" }", retryAfterSeconds = 60 }),
            Body("up"))));

        var inside = await _client.GetAsync("/maint?at=2026-03-02T02:30:00Z", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, inside.StatusCode);
        Assert.Equal("60", inside.Headers.GetValues("Retry-After").Single());
        Assert.Equal("up", await _client.GetStringAsync("/maint?at=2026-03-02T03:00:00Z", TestContext.Current.CancellationToken));
        Assert.Equal("up", await _client.GetStringAsync("/maint?at=2026-03-01T02:30:00Z", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Time_window_crosses_midnight_on_the_starting_day()
    {
        var days = TimeWindowProcessor.ParseDays("Fri")!;
        var from = new TimeOnly(22, 0);
        var to = new TimeOnly(6, 0);
        Assert.True(TimeWindowProcessor.IsInside(new DateTimeOffset(2026, 3, 6, 23, 0, 0, TimeSpan.Zero), from, to, days));
        Assert.True(TimeWindowProcessor.IsInside(new DateTimeOffset(2026, 3, 7, 5, 0, 0, TimeSpan.Zero), from, to, days));
        Assert.False(TimeWindowProcessor.IsInside(new DateTimeOffset(2026, 3, 6, 5, 0, 0, TimeSpan.Zero), from, to, days));
        Assert.Equal(7, TimeWindowProcessor.ParseDays("Sat-Fri")!.Count);
        Assert.Null(TimeWindowProcessor.ParseDays("Funday"));
    }

    [Fact]
    public async Task Freeze_clock_pins_and_shifts_date_now()
    {
        await _client.CreateFlowAsync(Flow("Frozen", "GET", "/frozen", CatchAll(Status(),
            Step("freeze-clock", new { mode = "fixed", at = "2028-02-29T12:00:00Z" }),
            Step("freeze-clock", new { mode = "shift", shift = "1.00:00:00" }),
            Body("{{ date.now | date.to_string '%Y-%m-%d' }} {{ date.parse '2020-01-01' | date.to_string '%Y' }}"))));
        Assert.Equal("2028-03-01 2020", await _client.GetStringAsync("/frozen", TestContext.Current.CancellationToken));
    }
}
