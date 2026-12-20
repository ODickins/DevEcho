using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using DevEcho.Server.Telemetry;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>
/// The spans OpenTelemetry auto-instrumentation picks up: ours (source "DevEcho") nested under ASP.NET Core's request span.
/// A listener stands in for the auto-instrumentation's SDK. Other test classes run at the same time, so every check
/// looks only at spans from this test's own trace or flow.
/// </summary>
public sealed class TracingTests : IDisposable
{
    private const string AspNetCoreSource = "Microsoft.AspNetCore";

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public TracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is DevEchoTelemetry.SourceName or AspNetCoreSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _factory.Dispose();
    }

    private static string Unique(string name) => $"{name} {Guid.NewGuid():N}";

    private static HttpRequestMessage Traced(HttpMethod method, string url, out ActivityTraceId traceId)
    {
        traceId = ActivityTraceId.CreateRandom();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("traceparent", $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01");
        return request;
    }

    private async Task<List<Activity>> SpansAsync(Func<Activity, bool> match, int atLeast = 1)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var found = _stopped.Where(match).ToList();
            if (found.Count >= atLeast)
            {
                return found;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        return _stopped.Where(match).ToList();
    }

    [Fact]
    public async Task A_mock_request_has_flow_and_step_spans_in_the_callers_trace()
    {
        var name = Unique("Traced");
        await _client.CreateFlowAsync(Flow(name, "GET", "/traced/{id}", CatchAll(Status("201"), Body("hello {{ request.route.id }}"))));

        using var request = Traced(HttpMethod.Get, "/traced/7", out var traceId);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var spans = await SpansAsync(a => a.TraceId == traceId, atLeast: 4);
        var server = Assert.Single(spans, a => a.Source.Name == AspNetCoreSource);
        Assert.Equal(name, server.GetTagItem(DevEchoTelemetry.FlowName));
        Assert.Equal(true, server.GetTagItem(DevEchoTelemetry.Matched));
        Assert.Equal("Catch-all", server.GetTagItem(DevEchoTelemetry.BranchName));

        var flow = Assert.Single(spans, a => a.OperationName == $"flow {name}");
        Assert.Equal(server.SpanId, flow.ParentSpanId);
        Assert.Equal("/traced/{id}", flow.GetTagItem(DevEchoTelemetry.FlowPath));
        Assert.Equal(201, flow.GetTagItem("http.response.status_code"));
        Assert.Equal(ActivityStatusCode.Unset, flow.Status);

        var steps = spans.Where(a => a.OperationName.StartsWith("step ", StringComparison.Ordinal)).OrderBy(a => a.StartTimeUtc).ToList();
        Assert.Equal(["step response-setup", "step scriban-body"], steps.Select(s => s.OperationName));
        Assert.All(steps, s => Assert.Equal(flow.SpanId, s.ParentSpanId));
        Assert.Equal(1, steps[1].GetTagItem(DevEchoTelemetry.StepIndex));
    }

    [Fact]
    public async Task A_failing_step_marks_its_span_and_the_flow_span_as_errors()
    {
        var name = Unique("Broken");
        await _client.CreateFlowAsync(Flow(name, "GET", "/traced-broken", CatchAll(Status(), Body("{{ 1 / request.query.zero }}"))));

        using var request = Traced(HttpMethod.Get, "/traced-broken?zero=0", out var traceId);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        var spans = await SpansAsync(a => a.TraceId == traceId, atLeast: 4);
        var step = Assert.Single(spans, a => a.OperationName == "step scriban-body");
        Assert.Equal(ActivityStatusCode.Error, step.Status);
        Assert.False(string.IsNullOrEmpty(step.StatusDescription));
        Assert.Equal(ActivityStatusCode.Error, Assert.Single(spans, a => a.OperationName == $"flow {name}").Status);
    }

    [Fact]
    public async Task Health_probes_are_left_out_of_traces()
    {
        using var request = Traced(HttpMethod.Get, "/admin/health/live", out var traceId);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var server = Assert.Single(await SpansAsync(a => a.TraceId == traceId));
        Assert.False(server.Recorded);
        Assert.False(server.IsAllDataRequested);

        // Everything else under the admin path is still traced.
        using var api = Traced(HttpMethod.Get, "/admin/api/flows", out var apiTrace);
        (await _client.SendAsync(api, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        Assert.True(Assert.Single(await SpansAsync(a => a.TraceId == apiTrace)).Recorded);
    }

    [Fact]
    public async Task Proxy_step_sends_our_trace_context_not_the_callers()
    {
        await _client.CreateFlowAsync(Flow(Unique("Upstream"), "GET", "/traced-upstream", CatchAll(Status(),
            Body("{{ request.headers.traceparent ?? \"none\" }}|{{ request.headers['x-kept'] }}"))));
        await _client.CreateFlowAsync(Flow(Unique("Proxy"), "GET", "/traced-proxy", CatchAll(Status(),
            Step("proxy", new { baseUrl = "http://localhost", pathMode = "rewrite", path = "/traced-upstream", useUpstreamStatus = true }))));

        using var request = Traced(HttpMethod.Get, "/traced-proxy", out var traceId);
        request.Headers.Add("X-Kept", "yes");
        var callerTraceParent = request.Headers.GetValues("traceparent").Single();
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        var parts = body.Split('|');
        Assert.Equal("yes", parts[1]);
        Assert.NotEqual(callerTraceParent, parts[0]);
        Assert.NotEmpty(await SpansAsync(a => a.TraceId == traceId && a.OperationName == "step proxy"));
    }

    [Fact]
    public async Task Callback_later_runs_in_its_own_trace_linked_to_the_request()
    {
        await _client.CreateFlowAsync(Flow(Unique("Receipt"), "POST", "/traced-receipt", CatchAll(Status("204"))));
        var name = Unique("Later");
        await _client.CreateFlowAsync(Flow(name, "POST", "/traced-later", CatchAll(Status("202"),
            Step("callback-later", new { method = "POST", url = "http://localhost/traced-receipt", delayMs = 0, body = "{}" }))));

        using var request = Traced(HttpMethod.Post, "/traced-later", out var traceId);
        Assert.Equal(HttpStatusCode.Accepted, (await _client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode);

        var callback = Assert.Single(await SpansAsync(a => a.OperationName == "callback POST" && (string?)a.GetTagItem(DevEchoTelemetry.FlowName) == name));
        Assert.NotEqual(traceId, callback.TraceId);
        Assert.Equal(default, callback.ParentSpanId);
        Assert.Contains(callback.Links, l => l.Context.TraceId == traceId);
        Assert.Equal(204, callback.GetTagItem("http.response.status_code"));
    }

    [Fact]
    public void Trace_context_headers_are_recognised()
    {
        Assert.True(DevEchoTelemetry.IsTraceContextHeader("traceparent"));
        Assert.True(DevEchoTelemetry.IsTraceContextHeader("TraceState"));
        Assert.True(DevEchoTelemetry.IsTraceContextHeader("baggage"));
        Assert.True(DevEchoTelemetry.IsTraceContextHeader("Request-Id"));
        Assert.False(DevEchoTelemetry.IsTraceContextHeader("Authorization"));
    }
}
