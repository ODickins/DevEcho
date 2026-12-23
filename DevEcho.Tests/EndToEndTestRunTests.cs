using System.Net;
using System.Net.Http.Json;
using DevEcho.Server.Admin;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Test and Debug send a request the way a caller would: same matching, same side effects, same history.</summary>
public sealed class EndToEndTestRunTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public EndToEndTestRunTests() => _client = _factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task<FlowTestResultDto> TestAsync(object flow, object request, Guid? flowId = null)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request, flowId }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<FlowTestResultDto>(Ct))!;
    }

    private async Task<DebugSessionDto> DebugToEndAsync(object flow, object request, bool fakeOutsideCalls = false)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request, fakeOutsideCalls }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var session = (await response.Content.ReadFromJsonAsync<DebugSessionDto>(Ct))!;
        while (!session.Finished)
        {
            Assert.Null(session.HistoryId); // Recorded once it's done, like a real request.
            Assert.Null(session.Exchange);
            session = (await (await _client.PostAsync($"/admin/api/debug/{session.SessionId}/step", null, Ct))
                .Content.ReadFromJsonAsync<DebugSessionDto>(Ct))!;
        }

        return session;
    }

    private static IEnumerable<string> Sorted(System.Text.Json.Nodes.JsonNode? headers) =>
        headers!.AsObject().Select(h => $"{h.Key}: {h.Value}").Order(StringComparer.Ordinal);

    private static readonly object Get = new { method = "GET", path = "/thing" };

    [Fact]
    public async Task A_test_is_recorded_like_the_same_real_request()
    {
        var flow = Flow("Thing", "POST", "/things/{id}", CatchAll(Status("201"), Step("tag-request", new { tags = "seen" }), Body("made {{ request.route.id }}")));
        var saved = await _client.CreateFlowAsync(flow);

        using var real = new HttpRequestMessage(HttpMethod.Post, "/things/7?a=b") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        real.Headers.Add("X-DevEcho-Flow-Id", saved.Id.ToString()); // Test asks for its flow this way.
        await _client.SendAsync(real, Ct);
        var test = await TestAsync(flow, new
        {
            method = "POST", path = "/things/7", query = new[] { new { name = "a", value = "b" } },
            headers = new[] { new { name = "Content-Type", value = "application/json; charset=utf-8" } }, body = "{}",
        }, saved.Id);

        var page = await _client.WaitForHistoryAsync(2);
        var tested = Assert.Single(page.Items, i => i.Id == test.HistoryId);
        var called = Assert.Single(page.Items, i => i.Id != test.HistoryId);
        Assert.Equal(called with { Id = tested.Id, Timestamp = tested.Timestamp, DurationMs = tested.DurationMs, Tags = tested.Tags }, tested);
        Assert.Equal(called.Tags, tested.Tags);

        var a = (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{called.Id}", Ct))!;
        var b = (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{tested.Id}", Ct))!;
        Assert.Equal(Sorted(a.RequestHeaders), Sorted(b.RequestHeaders));
        Assert.Equal(Sorted(a.ResponseHeaders), Sorted(b.ResponseHeaders));
        Assert.Equal(a.ResponseBody.Data, b.ResponseBody.Data);
        Assert.Equal("made 7", test.Body);
    }

    [Fact]
    public async Task Unsaved_edits_stand_in_for_the_saved_flow()
    {
        var saved = await _client.CreateFlowAsync(Flow("Thing", "GET", "/thing", CatchAll(Status("200"), Body("saved"))));
        var test = await TestAsync(Flow("Thing", "GET", "/thing", CatchAll(Status("200"), Body("edited"))), Get, saved.Id);
        Assert.Equal("edited", test.Body);
        Assert.Null(test.UsualFlowName);
        Assert.Equal("saved", await _client.GetStringAsync("/thing", Ct));
        Assert.All((await _client.WaitForHistoryAsync(2)).Items, i => Assert.Equal(saved.Id, i.FlowId));
    }

    [Fact]
    public async Task The_tested_flow_answers_even_when_real_requests_go_to_another()
    {
        await _client.CreateFlowAsync(Flow("Exact", "GET", "/things/one", CatchAll(Status("200"), Body("exact"))));
        var wide = Flow("Wide", "GET", "/things/{id}", CatchAll(Status("200"), Body("wide")));

        var test = await TestAsync(wide, new { method = "GET", path = "/things/one" });
        Assert.Equal("Exact", test.UsualFlowName);
        Assert.Equal("Wide", test.FlowName);
        Assert.Equal("wide", test.Body);

        var debugged = await DebugToEndAsync(wide, new { method = "GET", path = "/things/one" });
        Assert.Equal("Exact", debugged.UsualFlowName);
        Assert.Equal("Wide", debugged.FlowName);
        Assert.Null((await TestAsync(wide, new { method = "GET", path = "/things/two" })).UsualFlowName);
    }

    [Fact]
    public async Task A_flow_that_is_off_can_still_be_tested()
    {
        await _client.CreateFlowAsync(Flow("A first", "GET", "/thing", CatchAll(Status("200"), Body("live"))));
        var response = await _client.PostAsJsonAsync("/admin/api/flows/test", new
        {
            flow = new { name = "Z copy", method = "GET", pathTemplate = "/thing", enabled = false, branches = new[] { CatchAll(Status("200"), Body("off")) } },
            request = Get,
        }, Ct);
        var test = (await response.Content.ReadFromJsonAsync<FlowTestResultDto>(Ct))!;
        Assert.Equal("off", test.Body);
        Assert.Null(test.UsualFlowName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Side_effects_happen(bool debug)
    {
        var flow = Flow("Thing", "GET", "/thing", CatchAll(Status("200"),
            Step("expectations", new { name = "called" }),
            Step("callback-later", new { method = "POST", url = "http://localhost/back", body = "hi", delayMs = 1 }),
            Body("ok")));
        var id = debug ? (await DebugToEndAsync(flow, Get)).HistoryId : (await TestAsync(flow, Get)).HistoryId;

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/admin/api/expectations/called/verify?times=1", Ct)).StatusCode);
        // The test itself, the callback arriving at /back (we answer that too), and the callback we made, recorded last.
        var page = await _client.WaitForHistoryAsync(3);
        Assert.Contains(page.Items, i => i.Id == id && i.Kind == "request");
        Assert.Contains(page.Items, i => i.Kind == "callback");
    }

    [Fact]
    public async Task Debug_only_fakes_outside_calls_when_asked()
    {
        var flow = Flow("Thing", "GET", "/thing", CatchAll(Status("200"),
            Step("callback-later", new { method = "POST", url = "http://localhost/back", delayMs = 0 }), Body("ok")));
        var session = await DebugToEndAsync(flow, Get, fakeOutsideCalls: true);
        Assert.Contains("faked", session.Steps[1].Note);

        await Task.Delay(300, Ct);
        Assert.Equal(session.HistoryId, Assert.Single((await _client.WaitForHistoryAsync(1)).Items).Id);
    }

    [Fact]
    public async Task Debugging_a_request_no_flow_answers_is_recorded_too()
    {
        var session = await DebugToEndAsync(Flow("Thing", "GET", "/thing", CatchAll(Status())), new { method = "GET", path = "/nope" });
        Assert.Null(session.SessionId);
        var entry = Assert.Single((await _client.WaitForHistoryAsync(1)).Items);
        Assert.Equal(session.HistoryId, entry.Id);
        Assert.Null(entry.FlowId);
        Assert.Equal(404, entry.StatusCode);
        Assert.Equal(404, session.Exchange!.StatusCode);
        Assert.Equal("/nope", session.Exchange.Path);
    }

    [Fact]
    public async Task A_finished_debug_run_shows_the_request_and_the_response()
    {
        var flow = Flow("Thing", "POST", "/things/{id}", CatchAll(Status("201"), Body("made {{ request.route.id }}")));
        var request = new
        {
            method = "POST", path = "/things/7", query = new[] { new { name = "a", value = "b" } },
            headers = new[] { new { name = "Content-Type", value = "application/json" }, new { name = "X-Mine", value = "1" } }, body = "{\"n\":1}",
        };
        var exchange = (await DebugToEndAsync(flow, request)).Exchange!;

        Assert.Equal(("POST", "/things/7", "?a=b"), (exchange.Method, exchange.Path, exchange.QueryString));
        Assert.Equal("1", exchange.RequestHeaders["x-mine"]);
        Assert.Equal("{\"n\":1}", System.Text.Encoding.UTF8.GetString(exchange.RequestBody.Data!));
        Assert.Equal("application/json", exchange.RequestBody.ContentType);

        // The same answer Test shows for it.
        var test = await TestAsync(flow, request);
        Assert.Equal(test.StatusCode, exchange.StatusCode);
        Assert.Equal(test.Headers.OrderBy(h => h.Key), exchange.ResponseHeaders.OrderBy(h => h.Key));
        Assert.Equal("made 7", System.Text.Encoding.UTF8.GetString(exchange.ResponseBody.Data!));
        Assert.False(exchange.ConnectionClosed);
    }

    [Fact]
    public async Task A_finished_debug_run_shows_a_cut_off_response_as_received()
    {
        var session = await DebugToEndAsync(Flow("Thing", "GET", "/thing", CatchAll(Status("200"), Body("01234567"),
            Step("fault-injection", new { when = "always", fault = "truncate" }))), Get);
        Assert.True(session.Exchange!.ConnectionClosed);
        Assert.Equal("0123", System.Text.Encoding.UTF8.GetString(session.Exchange.ResponseBody.Data!));
    }

    [Theory]
    [InlineData("drop", null)]
    [InlineData("truncate", "0123")]
    [InlineData("hang", null)]
    public async Task Faults_show_what_the_caller_received(string fault, string? received)
    {
        var test = await TestAsync(Flow("Thing", "GET", "/thing", CatchAll(Status("200"), Body("01234567"),
            Step("fault-injection", new { when = "always", fault }))), Get);
        Assert.True(test.ConnectionClosed);
        Assert.Equal(received, test.Body);
        await _client.WaitForHistoryAsync(1);
    }

    [Fact]
    public async Task The_admin_path_is_never_mocked_or_recorded()
    {
        var flow = Flow("Thing", "GET", "/{**rest}", CatchAll(Status("200"), Body("x")));
        var test = await TestAsync(flow, new { method = "GET", path = "/admin/api/info" });
        Assert.Equal(404, test.StatusCode);
        Assert.Null(test.HistoryId);
        Assert.Contains("admin", test.Error);
        Assert.Null((await DebugToEndAsync(flow, new { method = "GET", path = "/admin/api/info" })).HistoryId);
    }
}
