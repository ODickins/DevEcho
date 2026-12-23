using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing.Processors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Call flow: running another flow's steps, and keeping the link through everything that happens to flows.</summary>
public sealed class CallFlowTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;
    private int _sent;

    public CallFlowTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Call(Guid flow, bool keepStatus = false, params (string Name, string Value)[] values) =>
        Step("call-flow", new { flowId = flow, keepStatus, values = values.Select(v => new { name = v.Name, value = v.Value }) });

    private static object CallRoute(string flow, string? flowName = null) => Step("call-flow", new { flow, flowName });

    private static object SetVar(string name, string value) => Step("set-variables", new { variables = new[] { new { name, value } } });

    /// <summary>401 with a body when there's no key; otherwise says who called and carries on.</summary>
    private static object CheckKey(string path = "/shared/check-key", bool enabled = false) => new
    {
        name = "Check key", method = "POST", pathTemplate = path, enabled, priority = 0,
        branches = new[]
        {
            Branch("No key", [Condition("header", "x-key", "notExists")], Status("401"), Body("""{"error":"no key"}""")),
            CatchAll(new { statusCode = 202, headers = new[] { new { name = "X-Checked", value = "yes" } } }, SetVar("customer", "\"c-\" + request.headers[\"x-key\"]")),
        },
    };

    private async Task<(int Status, string Body, HttpResponseMessage Response)> GetAsync(string path, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
        {
            request.Headers.Add("X-Key", key);
        }

        _sent++;
        var response = await _client.SendAsync(request, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response);
    }

    private async Task<JsonNode> LastRunAsync()
    {
        var id = (await _client.WaitForHistoryAsync(_sent)).Items[0].Id;
        return (await _client.GetFromJsonAsync<JsonNode>($"/admin/api/history/{id}", Ct))!;
    }

    private static string Trace(JsonNode steps) => string.Join(" | ", steps.AsArray().Select(s =>
        $"{new string('>', (int)s!["depth"]!)}{s["name"]}{((bool)s["skipped"]! ? " skipped" : "")}{((bool)s["success"]! ? "" : " failed")}"));

    private async Task<Dictionary<string, string[]>> ErrorsAsync(object flow, Guid? id = null)
    {
        var result = await (await _client.PostAsJsonAsync($"/admin/api/flows/validate{(id is null ? "" : $"?flowId={id}")}", flow, Ct)).Content.ReadFromJsonAsync<FlowValidationDto>(Ct);
        return result!.Errors.ToDictionary();
    }

    private async Task<FlowImportResult> ImportAsync(object flows, string onConflict = "skip", HttpClient? client = null)
    {
        var response = await (client ?? _client).PostAsJsonAsync($"/admin/api/flows/import?onConflict={onConflict}", flows, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<FlowImportResult>(Ct))!;
    }

    private async Task<JsonArray> ExportAsync(params Guid[] ids) =>
        (await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { ids }, Ct)).Content.ReadFromJsonAsync<JsonArray>(Ct))!;

    /// <summary>Puts a call into a saved flow without the checks a save makes, as two saves at the same moment could.</summary>
    private async Task ForceCallAsync(Guid from, Guid to)
    {
        await using var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        var branch = await db.FlowBranches.FirstAsync(b => b.FlowId == from, Ct);
        db.FlowProcessors.Add(new FlowProcessor { Id = Guid.CreateVersion7(), BranchId = branch.Id, Order = 50, Type = "call-flow", Settings = $$"""{"flowId":"{{to}}"}""" });
        await db.SaveChangesAsync(Ct);
        _factory.Services.GetRequiredService<FlowCache>().Invalidate();
    }

    [Fact]
    public async Task A_called_flow_answers_or_hands_back()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        await _client.CreateFlowAsync(Flow("Orders", "GET", "/orders", CatchAll(Status("201"), Call(check.Id), Body("{{ vars.customer }} {{ flow.name }} {{ steps.size }}"))));

        // It's switched off, so requests don't reach it, but the step does.
        _sent++;
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/shared/check-key", null, Ct)).StatusCode);

        var refused = await GetAsync("/orders");
        Assert.Equal((401, """{"error":"no key"}"""), (refused.Status, refused.Body));
        var run = await LastRunAsync();
        Assert.Equal("Response setup | Call flow | >Response setup | >Scriban body", Trace(run["steps"]!));
        Assert.Equal("“Check key” answered 401 in its No key branch", (string?)run["steps"]![1]!["note"]);
        Assert.Equal(("Orders", "Check key"), ((string?)run["flowName"], (string?)run["steps"]![1]!["calledFlow"]));

        // Handing back: our status, its headers and vars, and one entry for the whole call in steps.
        var allowed = await GetAsync("/orders", "7");
        Assert.Equal((201, "c-7 Orders 2"), (allowed.Status, allowed.Body));
        Assert.Equal("yes", allowed.Response.Headers.GetValues("X-Checked").Single());
        run = await LastRunAsync();
        Assert.Equal("Response setup | Call flow | >Response setup | >Set variables | Scriban body", Trace(run["steps"]!));
        Assert.Equal("Ran the Catch-all branch of “Check key”", (string?)run["steps"]![1]!["note"]);
    }

    [Fact]
    public async Task Values_reach_the_called_flow_and_our_status_can_stay()
    {
        var error = await _client.CreateFlowAsync(Flow("Error body", "GET", "/shared/error",
            CatchAll(Status("500"), Body("{{ previous.status_code }} {{ vars.reason }} {{ flow.name }} {{ steps.size }}"))));
        await _client.CreateFlowAsync(Flow("Gone", "GET", "/gone", CatchAll(Status("410"), Call(error.Id, true, ("reason", "\"no \" + request.method")))));
        await _client.CreateFlowAsync(Flow("Broken", "GET", "/broken", CatchAll(Status("410"), Call(error.Id, false, ("reason", "1 + 1")))));

        Assert.Equal((410, "410 no GET Error body 1"), Two(await GetAsync("/gone")));
        Assert.Equal((500, "500 2 Error body 1"), Two(await GetAsync("/broken")));

        static (int, string) Two((int Status, string Body, HttpResponseMessage) answer) => (answer.Status, answer.Body);
    }

    [Fact]
    public async Task A_bare_error_status_or_a_step_that_stops_ends_the_request()
    {
        var bare = await _client.CreateFlowAsync(Flow("Bare", "GET", "/shared/bare", CatchAll(Status("403"))));
        var auth = await _client.CreateFlowAsync(Flow("Auth", "GET", "/shared/auth", CatchAll(Status(), Step("auth-check", new { mode = "apiKey", apiKeys = "abc" }))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(bare.Id), Body("never"))));
        await _client.CreateFlowAsync(Flow("B", "GET", "/b", CatchAll(Status(), Call(auth.Id, true), Body("never"))));

        Assert.Equal((403, ""), ((await GetAsync("/a")).Status, (await GetAsync("/a")).Body));
        Assert.Equal(401, (await GetAsync("/b")).Status);
        Assert.Equal("Response setup | Call flow | >Response setup | >Auth check", Trace((await LastRunAsync())["steps"]!));
    }

    [Fact]
    public async Task When_no_branch_applies_we_carry_on()
    {
        var shared = await _client.CreateFlowAsync(Flow("Maybe", "GET", "/shared/maybe",
            Branch("Never", [Condition("header", "x-nope", "exists")], Status("500")), DisabledCatchAll()));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(shared.Id), Body("ours {{ flow.name }}"))));

        Assert.Equal("ours A", (await GetAsync("/a")).Body);
        Assert.Contains("No branch of “Maybe” applied", (string?)(await LastRunAsync())["steps"]![1]!["note"]);
    }

    [Fact]
    public async Task Stores_and_counters_of_a_called_flow_are_its_own()
    {
        var limit = await _client.CreateFlowAsync(Flow("Limit", "GET", "/shared/limit", CatchAll(Status(), Step("rate-limit", new { limit = 2, windowSeconds = 60 }))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(limit.Id), Body("a"))));
        await _client.CreateFlowAsync(Flow("B", "GET", "/b", CatchAll(Status(), Step("delay", new { milliseconds = 0 }), Call(limit.Id), Body("b"))));

        // One limit, whichever flow calls it.
        Assert.Equal(200, (await GetAsync("/a")).Status);
        Assert.Equal(200, (await GetAsync("/b")).Status);
        Assert.Equal(429, (await GetAsync("/a")).Status);
    }

    [Fact]
    public async Task An_error_in_a_called_flow_says_where_it_was()
    {
        var bad = await _client.CreateFlowAsync(Flow("Bad", "GET", "/shared/bad", CatchAll(Status(), SetVar("x", "null.y.z | object.nope"))));
        var middle = await _client.CreateFlowAsync(Flow("Middle", "GET", "/shared/middle", CatchAll(Status(), Call(bad.Id))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(middle.Id), Body("never"))));

        var answer = await GetAsync("/a");
        Assert.Equal(500, answer.Status);
        Assert.Equal("Bad", (string?)JsonNode.Parse(answer.Body)!["flow"]);
        var run = await LastRunAsync();
        Assert.Equal("Response setup | Call flow failed | >Response setup | >Call flow failed | >>Response setup | >>Set variables failed", Trace(run["steps"]!));
        Assert.StartsWith("Middle › Bad › Set variables: ", (string?)run["error"]);
    }

    [Fact]
    public async Task Check_response_only_looks_at_a_finished_answer()
    {
        const string spec = """{"openapi":"3.0.3","info":{"title":"t","version":"1"},"paths":{"/a":{"get":{"responses":{"200":{"description":"ok","content":{"text/plain":{}}}}}}}}""";
        object check = Step("check-response", new { openApi = spec });
        var shared = await _client.CreateFlowAsync(Flow("Shared", "GET", "/shared",
            Branch("Stop", [Condition("query", "stop", "exists")], Status("418"), Body("x"), check), CatchAll(Status(), check)));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(shared.Id), Body("ok", "text/plain"), check)));

        await GetAsync("/a");
        Assert.Equal("Response setup | Call flow | >Response setup | >Check response skipped | Scriban body | Check response", Trace((await LastRunAsync())["steps"]!));
        await GetAsync("/a?stop=1");
        var run = await LastRunAsync();
        Assert.Equal("Response setup | Call flow | >Response setup | >Scriban body | >Check response | Scriban body skipped | Check response", Trace(run["steps"]!));
        Assert.Equal(["spec mismatch"], run["tags"]!.AsArray().Select(t => (string?)t));
    }

    [Fact]
    public async Task A_preflight_finds_cors_in_a_called_flow()
    {
        var cors = await _client.CreateFlowAsync(Flow("CORS for all", "GET", "/shared/cors",
            Branch("Picky", [Condition("header", "x-key", "notExists")], Status("401")), CatchAll(Status(), Step("cors", new { allowedOrigins = "*" }))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(cors.Id), Body("a"))));

        var preflight = new HttpRequestMessage(HttpMethod.Options, "/a");
        preflight.Headers.Add("Origin", "http://localhost:3000");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        var response = await _client.SendAsync(preflight, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Saving_refuses_loops_missing_flows_and_a_second_body()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        const string at = "branches[0].processors[1].flowId";
        Assert.Contains("can't find", (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(Guid.NewGuid())))))[at][0]);
        Assert.Contains("is required", (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), Step("call-flow", new { })))))[at][0]);
        Assert.Contains("itself", (await ErrorsAsync(Flow("Check key", "GET", "/a", CatchAll(Status(), Call(check.Id))), check.Id))[at][0]);
        Assert.Contains("no flow at GET /nope", (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), CallRoute("GET /nope")))))[at][0]);
        Assert.Contains("method and path", (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), CallRoute("/nope")))))[at][0]);
        Assert.Contains("Move this step above Step 2 (Scriban body)",
            (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), Body("x"), Call(check.Id)))))["branches[0].processors[2].flowId"][0]);

        // B calls A, so A can't call B. A save is held to the same.
        var a = await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(check.Id))));
        var b = await _client.CreateFlowAsync(Flow("B", "GET", "/b", CatchAll(Status(), Call(a.Id))));
        var loop = Flow("Check key", "GET", "/c", CatchAll(Status(), Call(b.Id)));
        Assert.Contains("“B” already calls this flow", (await ErrorsAsync(loop, check.Id))[at][0]);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/admin/api/flows/{check.Id}", loop, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_called_flow_cant_start_writing_a_body_where_that_makes_two()
    {
        var shared = await _client.CreateFlowAsync(Flow("Headers", "GET", "/shared", CatchAll(Status())));
        await _client.CreateFlowAsync(Flow("Late", "GET", "/late", CatchAll(Status(), Body("x"), Call(shared.Id))));
        var errors = await ErrorsAsync(Flow("Headers", "GET", "/shared", CatchAll(Status(), Body("y"))), shared.Id);
        Assert.Contains("“Late” calls this flow after writing its own body", errors["branches[0].processors[1].type"][0]);
    }

    [Fact]
    public async Task Calls_go_five_flows_deep_and_no_further()
    {
        var last = await _client.CreateFlowAsync(Flow("F5", "GET", "/f5", CatchAll(Status(), SetVar("deep", "5"))));
        var bottom = last;
        for (var i = 4; i >= 1; i--)
        {
            last = await _client.CreateFlowAsync(Flow($"F{i}", "GET", $"/f{i}", CatchAll(Status(), Call(last.Id), Body("{{ vars.deep }}"))));
        }

        Assert.Equal("5", (await GetAsync("/f1")).Body);
        Assert.Contains("up to 5 deep", (await ErrorsAsync(Flow("F0", "GET", "/f0", CatchAll(Status(), Call(last.Id)))))["branches[0].processors[1].flowId"][0]);

        // Also from the other end: the flow at the bottom can't call one more.
        var extra = await _client.CreateFlowAsync(Flow("Extra", "GET", "/extra", CatchAll(Status())));
        Assert.Contains("up to 5 deep", (await ErrorsAsync(Flow("F5", "GET", "/f5", CatchAll(Status(), Call(extra.Id))), bottom.Id))["branches[0].processors[1].flowId"][0]);
    }

    [Fact]
    public async Task A_loop_or_too_many_calls_that_got_saved_end_with_an_error()
    {
        var a = await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status())));
        var b = await _client.CreateFlowAsync(Flow("B", "GET", "/b", CatchAll(Status(), Call(a.Id))));
        await ForceCallAsync(a.Id, b.Id);
        var answer = await GetAsync("/a");
        Assert.Equal(500, answer.Status);
        Assert.Contains("already running", answer.Body);
        Assert.Contains("already calls this flow", (await ErrorsAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(b.Id))), a.Id))["branches[0].processors[1].flowId"][0]);

        var leaf = await _client.CreateFlowAsync(Flow("Leaf", "GET", "/leaf", CatchAll(Status())));
        var ten = await _client.CreateFlowAsync(Flow("Ten", "GET", "/ten", CatchAll(Status(), [.. Enumerable.Repeat(Call(leaf.Id), 10)])));
        await _client.CreateFlowAsync(Flow("Hundred", "GET", "/hundred", CatchAll(Status(), [.. Enumerable.Repeat(Call(ten.Id), 10)])));
        Assert.Equal(200, (await GetAsync("/ten")).Status);
        Assert.Contains("already called 50 flows", (await GetAsync("/hundred")).Body);
    }

    [Fact]
    public async Task Deleting_a_called_flow_is_refused_unless_its_callers_go_too()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        var orders = await _client.CreateFlowAsync(Flow("Orders", "GET", "/orders", CatchAll(Status(), Call(check.Id))));

        var refused = await _client.DeleteAsync($"/admin/api/flows/{check.Id}", Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("“Check key” is called by “Orders”", (string?)(await refused.Content.ReadFromJsonAsync<JsonNode>(Ct))!["errorMessage"]);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync("/admin/api/flows/delete", new { ids = new[] { check.Id } }, Ct)).StatusCode);
        Assert.Equal(2, (await _client.GetFromJsonAsync<JsonArray>("/admin/api/flows", Ct))!.Count);

        (await _client.PostAsJsonAsync("/admin/api/flows/delete", new { ids = new[] { check.Id, orders.Id } }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await _client.GetFromJsonAsync<JsonArray>("/admin/api/flows", Ct))!);
    }

    [Fact]
    public async Task The_link_survives_a_rename_a_duplicate_and_going_back_to_an_earlier_version()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        var orders = await _client.CreateFlowAsync(Flow("Orders", "GET", "/orders", CatchAll(Status(), Call(check.Id), Body("ok"))));
        (await _client.PutAsJsonAsync($"/admin/api/flows/{check.Id}", CheckKey("/moved"), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(401, (await GetAsync("/orders")).Status);

        var copy = await (await _client.PostAsync($"/admin/api/flows/{orders.Id}/duplicate", null, Ct)).Content.ReadFromJsonAsync<FlowDto>(Ct);
        Assert.Equal(check.Id.ToString(), (string?)copy!.Branches[0].Processors![1].Settings!["flowId"]);

        (await _client.PutAsJsonAsync($"/admin/api/flows/{orders.Id}", Flow("Orders", "GET", "/orders", CatchAll(Status(), Body("ok"))), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(200, (await GetAsync("/orders")).Status);
        var versions = $"/admin/api/flows/{orders.Id}/versions";
        var version = (await _client.GetFromJsonAsync<FlowVersionsDto>(versions, Ct))!.Items[0].Id;
        Assert.Contains("\"before\":\"Check key\"", await _client.GetStringAsync($"{versions}/{version}/changes", Ct));
        (await _client.PostAsync($"{versions}/{version}/restore", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(401, (await GetAsync("/orders")).Status);

        // An earlier version that calls a flow deleted since can't come back, and says why.
        (await _client.PutAsJsonAsync($"/admin/api/flows/{orders.Id}", Flow("Orders", "GET", "/orders", CatchAll(Status(), Body("ok"))), Ct)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/admin/api/flows/delete", new { ids = new[] { copy.Id, check.Id } }, Ct)).EnsureSuccessStatusCode();
        var gone = await _client.PostAsync($"{versions}/{version}/restore", null, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, gone.StatusCode);
        Assert.Contains("deleted", await gone.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Export_brings_the_called_flows_and_import_links_them_again()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        var orders = await _client.CreateFlowAsync(Flow("Orders", "GET", "/a-orders", CatchAll(Status(), Call(check.Id), Body("ok"))));
        var export = await ExportAsync(orders.Id);
        Assert.Equal(2, export.Count);
        var call = export.Single(f => (string?)f!["name"] == "Orders")!["branches"]![0]!["processors"]![1]!["settings"]!;
        Assert.Equal(("POST /shared/check-key", "Check key", null), ((string?)call["flow"], (string?)call["flowName"], (string?)call["flowId"]));

        // Elsewhere, with the caller first in the file.
        using var factory = new DevEchoFactory();
        using var other = factory.CreateClient();
        var reversed = new JsonArray([.. export.OrderByDescending(f => (string?)f!["name"]).Select(f => f!.DeepClone())]);
        Assert.Equal(["Orders (GET /a-orders)", "Check key (POST /shared/check-key)"], (await ImportAsync(reversed, client: other)).Created);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/a-orders", Ct)).StatusCode);

        // Here: replacing keeps ids and makes no versions, as nothing changed. Keeping both links the copies to each other.
        Assert.Equal(2, (await ImportAsync(export, "replace")).Replaced.Count);
        Assert.Empty((await _client.GetFromJsonAsync<FlowVersionsDto>($"/admin/api/flows/{orders.Id}/versions", Ct))!.Items);
        Assert.Equal(2, (await ImportAsync(export, "keep")).Created.Count);
        var flows = (await _client.GetFromJsonAsync<List<FlowDto>>("/admin/api/flows", Ct))!;
        var copy = flows.Single(f => f.Name == "Orders" && f.Id != orders.Id);
        Assert.Equal(flows.Single(f => f.Name == "Check key" && f.Id != check.Id).Id.ToString(), (string?)copy.Branches[0].Processors![1].Settings!["flowId"]);
    }

    [Fact]
    public async Task Import_leaves_out_flows_whose_call_cant_work()
    {
        var result = await ImportAsync(new[]
        {
            Flow("Fine", "GET", "/fine", CatchAll(Status())),
            Flow("Outer", "GET", "/outer", CatchAll(Status(), CallRoute("GET /orphan"))),
            Flow("Orphan", "GET", "/orphan", CatchAll(Status(), CallRoute("GET /missing"))),
            Flow("Loop 1", "GET", "/loop1", CatchAll(Status(), CallRoute("GET /loop2"))),
            Flow("Loop 2", "GET", "/loop2", CatchAll(Status(), CallRoute("GET /loop1"))),
        });
        Assert.Equal(["Fine (GET /fine)"], result.Created);
        Assert.Equal(["Outer", "Orphan", "Loop 1", "Loop 2"], result.Problems.Select(p => p.Name));
        Assert.Equal("branches[0].processors[1].flowId", result.Problems[0].Errors.Keys.Single());
    }

    [Fact]
    public async Task Importing_a_caller_that_writes_two_bodies_doesnt_hold_back_the_flow_it_calls()
    {
        var result = await ImportAsync(new[]
        {
            Flow("Two bodies", "GET", "/two", CatchAll(Status(), Body("mine"), CallRoute("GET /answers"))),
            Flow("Answers", "GET", "/answers", CatchAll(Status(), Body("shared"))),
        });
        Assert.Equal(["Answers (GET /answers)"], result.Created);
        Assert.Contains("Move this step above", result.Problems.Single().Errors.Values.Single().Single());
    }

    [Fact]
    public async Task Flows_that_share_an_idempotency_key_step_never_get_each_others_answers()
    {
        var shared = await _client.CreateFlowAsync(Flow("Once", "POST", "/once", CatchAll(Status(), Step("idempotency-key", new { }))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(shared.Id), Body("a {{ guid }}"))));
        await _client.CreateFlowAsync(Flow("B", "GET", "/b", CatchAll(Status(), Call(shared.Id), Body("b"))));
        var first = await SendAsync("/a");
        Assert.StartsWith("a ", first);
        Assert.Equal(first, await SendAsync("/a"));
        Assert.Equal("b", await SendAsync("/b"));

        async Task<string> SendAsync(string path)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Idempotency-Key", "k1");
            return await (await _client.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct);
        }
    }

    [Fact]
    public async Task A_file_with_a_very_long_line_of_calls_is_turned_down_quickly()
    {
        const int count = 1500;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await ImportAsync(Enumerable.Range(0, count).Select(i => Flow($"F{i}", "GET", $"/f{i}", CatchAll(Status(), CallRoute($"GET /f{i + 1}")))));
        Assert.Empty(result.Created);
        Assert.Equal(count, result.Problems.Count);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 30);
    }

    [Fact]
    public async Task Test_uses_the_flow_in_the_editor_also_when_another_flow_calls_it()
    {
        var shared = await _client.CreateFlowAsync(Flow("Shared", "GET", "/shared", CatchAll(Status(), SetVar("v", "\"old\""))));
        await _client.CreateFlowAsync(Flow("A", "GET", "/a", CatchAll(Status(), Call(shared.Id), Body("{{ vars.v }}"))));
        var edited = Flow("Shared", "GET", "/shared", CatchAll(Status(), SetVar("v", "\"new\"")));
        var result = await (await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow = edited, flowId = shared.Id, request = new { method = "GET", path = "/a" } }, Ct))
            .Content.ReadFromJsonAsync<JsonNode>(Ct);
        Assert.Equal("new", (string?)result!["body"]);
        Assert.Equal("old", (await GetAsync("/a")).Body);
    }

    [Fact]
    public async Task The_debugger_steps_into_the_called_flow()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        var flow = Flow("Orders", "GET", "/orders", CatchAll(Status("201"), Call(check.Id), Body("ok")));
        var request = new { method = "GET", path = "/orders", headers = new[] { new { name = "X-Key", value = "7" } } };
        var session = (await (await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request }, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        Assert.Equal(["0", "1", "2"], Keys(session));

        var seen = new List<string>();
        while (!(bool)session["finished"]!)
        {
            var next = session["processors"]![(int)session["position"]!]!;
            seen.Add($"{next["key"]} {next["flowName"]}");
            session = (await (await _client.PostAsync($"/admin/api/debug/{session["sessionId"]}/step", null, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        }

        Assert.Equal(["0 Orders", "1 Orders", "1/0 Check key", "1/1 Check key", "2 Orders"], seen);
        Assert.Equal(["0", "1", "1/0", "1/1", "2"], Keys(session));
        Assert.Equal((201, "Orders"), ((int)session["state"]!["response"]!["status_code"]!, (string?)session["flowName"]));

        static IEnumerable<string?> Keys(JsonNode s) => s["processors"]!.AsArray().Select(p => (string?)p!["key"]);
    }

    [Fact]
    public async Task The_template_helper_sees_what_a_called_flow_saved()
    {
        var check = await _client.CreateFlowAsync(CheckKey());
        var branch = CatchAll(Status(), Call(check.Id), Body(""));
        var preview = await (await _client.PostAsJsonAsync("/admin/api/templates/preview", new
        {
            flow = Flow("Orders", "GET", "/orders", branch), branch, processorIndex = 2, template = "{{ vars.customer }}",
            request = new { method = "GET", path = "/orders", headers = new[] { new { name = "X-Key", value = "7" } } },
        }, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct);
        Assert.Equal("c-7", (string?)preview!["check"]!["output"]);
    }

    [Fact]
    public async Task Copies_of_the_body_in_called_flows_steps_stay_within_a_limit()
    {
        var shared = await _client.CreateFlowAsync(Flow("Shared", "GET", "/shared", CatchAll(Status(), [.. Enumerable.Range(0, 20).Select(i => SetVar($"v{i}", "1"))])));
        await _client.CreateFlowAsync(Flow("Big", "GET", "/big",
            CatchAll(Status(), [Body("{{ for i in 1..1000 }}{{ \"x\" | string.pad_left 1000 }}{{ end }}"), .. Enumerable.Repeat(Call(shared.Id), 5)])));
        Assert.Equal(200, (await GetAsync("/big")).Status);
        var steps = (await LastRunAsync())["steps"]!.AsArray();
        Assert.Equal(2 + 5 * 22, steps.Count);
        Assert.InRange(steps.Where(s => (int)s!["depth"]! > 0).Sum(s => ((string?)s!["body"])?.Length ?? 0), 1, 4 * 1024 * 1024);
    }
}
