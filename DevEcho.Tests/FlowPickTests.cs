using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Flows;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Callers asking for one flow or one group with a header.</summary>
public sealed class FlowPickTests : IDisposable
{
    private const string ById = "X-DevEcho-Flow-Id";
    private const string ByGroup = "X-DevEcho-Group-Name";

    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public FlowPickTests() => _client = _factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private Task<FlowDto> CreateAsync(string name, string? group = null, int priority = 0, bool enabled = true, string method = "GET", string path = "/thing", object? branch = null) =>
        _client.CreateFlowAsync(new { name, method, pathTemplate = path, enabled, priority, group, branches = new[] { branch ?? CatchAll(Status(), Body(name)) } });

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<string> GetAsync(params (string Name, string Value)[] headers)
    {
        var response = await SendAsync(HttpMethod.Get, "/thing", headers);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string reason)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.Contains("X-DevEcho-Unmatched"));
        Assert.Contains(reason, response.Headers.GetValues("X-DevEcho-Error").Single());
        Assert.Contains(reason, (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_group_header_picks_between_flows_on_one_route()
    {
        await CreateAsync("Up", "Happy", priority: 5);
        await CreateAsync("Down", "Sad");
        await CreateAsync("Worse", "Sad", priority: -1);

        Assert.Equal("Up", await GetAsync());
        Assert.Equal("Up", await GetAsync((ByGroup, "Happy")));
        Assert.Equal("Down", await GetAsync((ByGroup, "Sad")));
        Assert.Equal("Down", await GetAsync(("x-devecho-group-name", " sad ")));
    }

    [Fact]
    public async Task A_group_falls_through_to_its_own_flows_only()
    {
        await CreateAsync("Outside");
        await CreateAsync("Picky", "Sad", 9, branch: DisabledCatchAll());
        await AssertRefusedAsync(await SendAsync(HttpMethod.Get, "/thing", (ByGroup, "Sad")), "1 flow(s) that matched GET /thing, but none of their branches' conditions passed");

        await CreateAsync("Next", "Sad");
        Assert.Equal("Next", await GetAsync((ByGroup, "Sad")));
    }

    [Fact]
    public async Task A_flow_id_beats_priority_and_the_group_header()
    {
        await CreateAsync("Up", "Happy", priority: 5);
        var down = await CreateAsync("Down", "Sad");
        Assert.Equal("Down", await GetAsync((ById, down.Id.ToString())));
        Assert.Equal("Down", await GetAsync((ById, down.Id.ToString().ToUpperInvariant()), (ByGroup, "Happy")));
    }

    [Fact]
    public async Task A_group_name_can_be_percent_encoded()
    {
        await CreateAsync("Plain", priority: 5);
        await CreateAsync("Encoded", "Köln, 50%");
        await CreateAsync("Literal", "50%25");
        Assert.Equal("Encoded", await GetAsync((ByGroup, "K%C3%B6ln%2C%2050%25")));
        Assert.Equal("Literal", await GetAsync((ByGroup, "50%25")));
    }

    [Fact]
    public async Task What_cannot_answer_is_refused_with_the_reason()
    {
        await CreateAsync("Other", priority: 9);
        var off = await CreateAsync("Off", "Mixed", enabled: false);
        var post = await CreateAsync("Post", "Mixed", method: "POST");
        var picky = await CreateAsync("Picky", branch: DisabledCatchAll());
        var asleep = await CreateAsync("Asleep", "Night");
        var night = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/flow-groups", Ct))!.Single(g => (string?)g!["name"] == "Night")!["id"];
        (await _client.PatchAsJsonAsync($"/admin/api/flow-groups/{night}", new { enabled = false }, Ct)).EnsureSuccessStatusCode();

        async Task Refused(string header, string value, string reason) =>
            await AssertRefusedAsync(await SendAsync(HttpMethod.Get, "/thing", (header, value)), reason);

        await Refused(ById, "nope", "'nope', which isn't a flow id");
        await Refused(ById, Guid.NewGuid().ToString(), "which we don't have");
        await Refused(ById, off.Id.ToString(), "'Off', which is switched off");
        await Refused(ById, asleep.Id.ToString(), "'Asleep', which is in the group 'Night', and that is switched off");
        await Refused(ById, post.Id.ToString(), "'Post', which answers POST /thing, not GET /thing");
        await Refused(ById, picky.Id.ToString(), "'Picky', which matched GET /thing, but none of its branches' conditions passed");
        await Refused(ByGroup, "Nobody", "no flow is in a group with that name");
        await Refused(ByGroup, "Night", "'Night', which is switched off");
        await Refused(ByGroup, "Mixed", "'Mixed', which has no flow switched on that matches GET /thing");
        Assert.All((await _client.WaitForHistoryAsync(9)).Items, i => Assert.Null(i.FlowId));
    }

    [Theory]
    [InlineData(ById)]
    [InlineData(ByGroup)]
    public void An_empty_header_is_refused(string header)
    {
        // Straight to the code: the in-memory test client leaves empty headers out.
        var pick = FlowPick.FromHeaders(new Dictionary<string, string> { [header] = " " }, [], []);
        Assert.StartsWith($"{header} is empty", pick.Explain("GET", "/thing", 0));
    }

    [Fact]
    public async Task A_preflight_goes_to_the_flow_asked_for()
    {
        object Cors(string origin) => CatchAll(Status(), Step("cors", new { allowedOrigins = origin }), Body("x"));
        await CreateAsync("First", priority: 5, branch: Cors("http://first"));
        var second = await CreateAsync("Second", branch: Cors("http://second"));
        var response = await SendAsync(HttpMethod.Options, "/thing",
            (ById, second.Id.ToString()), ("Origin", "http://second"), ("Access-Control-Request-Method", "GET"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("http://second", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Test_and_debug_ignore_these_headers_from_the_editor_and_ask_for_their_own_flow()
    {
        var other = await CreateAsync("Other", "Elsewhere", priority: 9);
        var mine = await CreateAsync("Mine");
        var flow = Flow("Mine", "GET", "/thing", CatchAll(Status(), Body("edited {{ request.headers['x-devecho-flow-id'] }}")));
        var request = new
        {
            method = "GET", path = "/thing",
            headers = new[] { new { name = ById, value = other.Id.ToString() }, new { name = ByGroup, value = "Elsewhere" } },
        };

        async Task<FlowTestResultDto> TestAsync(Guid? flowId) =>
            (await (await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request, flowId }, Ct)).Content.ReadFromJsonAsync<FlowTestResultDto>(Ct))!;

        var saved = await TestAsync(mine.Id);
        Assert.Equal($"edited {mine.Id}", saved.Body);
        Assert.Equal("Other", saved.UsualFlowName);
        Assert.Equal("edited", (await TestAsync(null)).Body!.Trim());

        var session = (await (await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request, flowId = mine.Id }, Ct)).Content.ReadFromJsonAsync<DebugSessionDto>(Ct))!;
        Assert.Equal("Mine", session.FlowName);
        Assert.Equal("Other", session.UsualFlowName);
    }

    [Fact]
    public async Task A_test_the_flow_cannot_answer_says_why_and_reaches_no_other_flow()
    {
        await CreateAsync("Other", path: "/{**rest}");
        var response = await _client.PostAsJsonAsync("/admin/api/flows/test",
            new { flow = Flow("Mine", "GET", "/thing", CatchAll(Status())), request = new { method = "GET", path = "/else" } }, Ct);
        var test = (await response.Content.ReadFromJsonAsync<FlowTestResultDto>(Ct))!;
        Assert.Equal(404, test.StatusCode);
        Assert.Null(test.FlowName);
        Assert.Equal("Other", test.UsualFlowName);
        Assert.Contains("'Mine' answers GET /thing, not GET /else.", test.Body);
    }

    [Theory]
    [InlineData("proxy")]
    [InlineData("record-replay")]
    public async Task The_headers_are_not_sent_on(string step)
    {
        await CreateAsync("Real", path: "/real/{**rest}");
        var front = await CreateAsync("Front", path: "/front", branch: CatchAll(Status(), Step(step, new { baseUrl = "http://localhost/real" })));

        // The real API is this server too, so it would refuse a call that still asks for "Front".
        var response = await SendAsync(HttpMethod.Get, "/front", (ById, front.Id.ToString()), (ByGroup, "Nobody"));
        Assert.Equal("Real", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_flow_made_from_history_leaves_the_headers_out()
    {
        await CreateAsync("Other", priority: 3);
        await SendAsync(HttpMethod.Get, "/thing", (ByGroup, "Nobody"), ("Accept", "text/plain"));
        var entry = Assert.Single((await _client.WaitForHistoryAsync(1)).Items);
        var draft = (await _client.GetFromJsonAsync<HistoryFlowDto>($"/admin/api/history/{entry.Id}/flow", Ct))!;
        Assert.DoesNotContain(draft.Flow.ExampleRequest!.Headers!, h => h.Name!.StartsWith("x-devecho", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, draft.Flow.Priority); // "Other" was never tried, so there is no reason to go behind it.
    }
}
