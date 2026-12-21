using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.History;
using DevEcho.Server.Processing.Processors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

public sealed class EchoTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public EchoTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Scriban_body_and_response_setup_build_the_response()
    {
        await _client.CreateFlowAsync(Flow("Send SMS", "POST", "/api/sms/{provider}/send",
            Branch("Has phone", [Condition("json", "phone", "exists")],
                new
                {
                    statusCode = 202,
                    headers = new[] { new { name = "X-Provider", value = "{{ request.route.provider }}" } },
                },
                Body("{\"to\": {{ to_json request.json.phone }}, \"page\": \"{{ request.query.page }}\"}", "application/json")),
            CatchAll(Status("400"))));

        var ok = await _client.PostAsync("/api/sms/twilio/send?page=2", new StringContent("{\"phone\":\"+447700900123\"}", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        Assert.Equal("twilio", ok.Headers.GetValues("X-Provider").Single());
        Assert.Equal("Send SMS", ok.Headers.GetValues("X-DevEcho-Flow").Single());
        Assert.Equal("application/json", ok.Content.Headers.ContentType?.MediaType);
        var json = JsonNode.Parse(await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("+447700900123", (string?)json["to"]);
        Assert.Equal("2", (string?)json["page"]);

        var bad = await _client.PostAsync("/api/sms/twilio/send", new StringContent("{}", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var wrongMethod = await _client.GetAsync("/api/sms/twilio/send", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, wrongMethod.StatusCode);
    }

    [Fact]
    public async Task Status_codes_must_be_whole_numbers_in_range()
    {
        var bad = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad", "GET", "/bad-status", CatchAll(new { statusCode = "{{ 200 }}" })), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("between 200 and 599", await bad.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var tooBig = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Big", "GET", "/big-status", CatchAll(new { statusCode = 700 })), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);

        // Older flows saved the code as text; that still works.
        await _client.CreateFlowAsync(Flow("Text", "GET", "/text-status", CatchAll(Status("418"))));
        Assert.Equal((HttpStatusCode)418, (await _client.GetAsync("/text-status", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Steps_can_be_named_and_the_name_shows_in_the_trace()
    {
        var named = new { type = "fake-data", enabled = true, name = "Fake customer", settings = JsonNode.Parse("{\"saveAs\":\"customer\"}") };
        var flow = await _client.CreateFlowAsync(Flow("Named", "GET", "/named", CatchAll(Status(), named, Body("ok"))));
        Assert.Equal("Fake customer", flow.Branches[0].Processors![1].Name);
        Assert.Null(flow.Branches[0].Processors![2].Name);

        await _client.GetAsync("/named", TestContext.Current.CancellationToken);
        var page = await _client.WaitForHistoryAsync(1);
        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken);
        var names = detail!.Steps!.AsArray().Select(s => (string?)s!["name"]).ToList();
        Assert.Equal(["Response setup", "Fake customer", "Scriban body"], names);

        var tooLong = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Long name", "GET", "/long-name",
            CatchAll(Status(), new { type = "delay", enabled = true, name = new string('x', 81), settings = new { milliseconds = 1 } })), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task First_branch_whose_conditions_pass_wins()
    {
        await _client.CreateFlowAsync(Flow("Secure", "GET", "/secure",
            Branch("Valid key", [Condition("header", "X-ApiKey", "equals", "123")], Status("200"), Body("welcome")),
            CatchAll(Status("401"), Body("go away"))));

        var allowed = new HttpRequestMessage(HttpMethod.Get, "/secure") { Headers = { { "X-ApiKey", "123" } } };
        var allowedResponse = await _client.SendAsync(allowed, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.Equal("welcome", await allowedResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Valid key", allowedResponse.Headers.GetValues("X-DevEcho-Branch").Single());

        var wrongKey = new HttpRequestMessage(HttpMethod.Get, "/secure") { Headers = { { "X-ApiKey", "999" } } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(wrongKey, TestContext.Current.CancellationToken)).StatusCode);
        var noKey = await _client.GetAsync("/secure", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
        Assert.Equal("Catch-all", noKey.Headers.GetValues("X-DevEcho-Branch").Single());
    }

    [Fact]
    public async Task Json_query_and_template_conditions_work()
    {
        await _client.CreateFlowAsync(Flow("Orders", "QUERY", "/orders",
            Branch("Big order", [Condition("json", "order.items[1].qty", "equals", "10")], Status("200"), Body("big")),
            Branch("Debug", [Condition("query", "debug", "exists")], Status("200"), Body("debug")),
            Branch("Template", [Condition("template", null, "equals", "{{ request.body | string.contains \"vip\" }}")], Status("200"), Body("vip")),
            DisabledCatchAll()));

        async Task<string> Send(string url, string body)
        {
            var message = new HttpRequestMessage(new HttpMethod("QUERY"), url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            var response = await _client.SendAsync(message);
            return $"{(int)response.StatusCode}:{await response.Content.ReadAsStringAsync()}";
        }

        Assert.Equal("200:big", await Send("/orders", "{\"order\":{\"items\":[{\"qty\":1},{\"qty\":10}]}}"));
        Assert.Equal("200:debug", await Send("/orders?debug=1", "{}"));
        Assert.Equal("200:vip", await Send("/orders", "{\"tier\":\"vip\"}"));
        Assert.StartsWith("404:", await Send("/orders", "{}"));
    }

    [Fact]
    public async Task Json_conditions_accept_a_jsonpath_root()
    {
        await _client.CreateFlowAsync(Flow("Sms", "POST", "/jsonpath-root",
            Branch("Valid", [
                Condition("json", "$.ApiKey", "regex", "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"),
                Condition("json", "$.Message", "exists"),
            ], Status("200"), Body("ok")),
            DisabledCatchAll()));

        var content = new StringContent($"{{\"ApiKey\":\"{Guid.NewGuid()}\",\"Message\":\"hi\"}}", Encoding.UTF8, "application/json");
        var response = await _client.PostAsync("/jsonpath-root", content, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Every_flow_gets_a_catch_all_branch_last()
    {
        var flow = await _client.CreateFlowAsync(Flow("Auto", "GET", "/auto",
            Branch("Special", [Condition("query", "special", "exists")], Status("202"))));

        Assert.Equal(2, flow.Branches.Count);
        Assert.True(flow.Branches[^1].IsCatchAll);
        Assert.Equal("Catch-all", flow.Branches[^1].Name);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/auto", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await _client.GetAsync("/auto?special", TestContext.Current.CancellationToken)).StatusCode);

        var withConditions = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad", "GET", "/bad",
            new { name = "Catch-all", enabled = true, isCatchAll = true, conditions = new[] { Condition("query", "x", "exists") }, processors = new[] { Step("response-setup", Status()) } }), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, withConditions.StatusCode);
    }

    [Fact]
    public async Task Falls_through_to_the_next_flow_when_no_branch_passes()
    {
        await _client.CreateFlowAsync(new
        {
            name = "Specific", method = "GET", pathTemplate = "/items/{id}", priority = 10, enabled = true,
            branches = new[] { Branch("Only 42", [Condition("route", "id", "equals", "42")], Status(), Body("forty-two")), DisabledCatchAll() },
        });
        await _client.CreateFlowAsync(Flow("General", "ANY", "/items/{**rest}", Branch("All", null, Status(), Body("general"))));

        Assert.Equal("forty-two", await _client.GetStringAsync("/items/42", TestContext.Current.CancellationToken));
        Assert.Equal("general", await _client.GetStringAsync("/items/7", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Processors_can_build_on_the_previous_output()
    {
        await _client.CreateFlowAsync(Flow("Chain", "GET", "/chain",
            Branch("Default", null, Status("201"),
                Step("set-variables", new { variables = new[] { new { name = "upper", value = "request.query.name | string.upcase" } } }),
                Body("{{ vars.upper }} after {{ previous.type }}, status {{ previous.status_code }}, {{ steps.size }} steps"))));

        var response = await _client.GetAsync("/chain?name=oliver", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("OLIVER after set-variables, status 201, 2 steps", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // History keeps each step's output and note, i.e. what the next step saw as previous.
        var page = await _client.WaitForHistoryAsync(1);
        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken);
        var steps = detail!.Steps!.AsArray();
        Assert.Equal(3, steps.Count);
        Assert.Equal(201, (int?)steps[0]!["statusCode"]);
        Assert.Equal("Set vars.upper", (string?)steps[1]!["note"]);
    }

    [Fact]
    public async Task Unmatched_requests_get_404_with_the_request_echoed()
    {
        var response = await _client.PutAsync("/nothing/here", new StringContent("hello"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("PUT", (string?)json["request"]!["method"]);
        Assert.Equal("hello", (string?)json["request"]!["body"]);
    }

    [Fact]
    public async Task Processor_errors_return_500_and_are_recorded()
    {
        await _client.CreateFlowAsync(Flow("Broken", "GET", "/broken", Branch("Default", null, Status(), Body("{{ math.round \"x\" }}"))));

        var response = await _client.GetAsync("/broken", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.Contains("X-DevEcho-Error"));

        var page = await _client.WaitForHistoryAsync(1, "?errorsOnly=true");
        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(detail!.Error));
        Assert.Equal("Default", detail.BranchName);
        Assert.Equal(2, detail.Steps!.AsArray().Count);
    }

    [Fact]
    public async Task History_records_requests_and_filters_by_flow()
    {
        var flow = await _client.CreateFlowAsync(Flow("Ping", "GET", "/ping", Branch("Default", null, Status(), Body("pong"))));

        await _client.GetAsync("/ping?a=1", TestContext.Current.CancellationToken);
        await _client.GetAsync("/other", TestContext.Current.CancellationToken);

        var all = await _client.WaitForHistoryAsync(2);
        Assert.Equal(2, all.Items.Count);

        var forFlow = await _client.WaitForHistoryAsync(1, $"?flowId={flow.Id}");

        var newest = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{all.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(newest!.NewerId);
        Assert.Equal(all.Items[1].Id, newest.OlderId);
        var scoped = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{forFlow.Items[0].Id}?flowId={flow.Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(scoped!.NewerId);
        Assert.Null(scoped.OlderId);
        var entry = Assert.Single(forFlow.Items);
        Assert.Equal("/ping", entry.Path);
        Assert.Equal("?a=1", entry.QueryString);
        Assert.Equal("Default", entry.BranchName);

        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{entry.Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("pong", Encoding.UTF8.GetString(detail!.ResponseBody.Data!));
        Assert.Equal(4, detail.ResponseBody.Size);
    }

    [Fact]
    public async Task History_keeps_raw_request_bytes_and_serves_them_for_download()
    {
        await _client.CreateFlowAsync(Flow("Upload", "POST", "/upload", Branch("Default", null, Status("201"))));

        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80 };
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("image/png");
        Assert.Equal(HttpStatusCode.Created, (await _client.PostAsync("/upload", content, TestContext.Current.CancellationToken)).StatusCode);

        var page = await _client.WaitForHistoryAsync(1);
        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(bytes, detail!.RequestBody.Data);
        Assert.Equal(bytes.Length, detail.RequestBody.Size);
        Assert.Equal("image/png", detail.RequestBody.ContentType);
        Assert.False(detail.RequestBody.Truncated);

        var download = await _client.GetAsync($"/admin/api/history/{page.Items[0].Id}/body/request", TestContext.Current.CancellationToken);
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cleanup_deletes_history_older_than_retention()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DevEchoDbContext>();
            db.History.AddRange(
                new HistoryEntry { Timestamp = DateTime.UtcNow.AddDays(-30), Method = "GET", Path = "/old" },
                new HistoryEntry { Timestamp = DateTime.UtcNow.AddMinutes(-5), Method = "GET", Path = "/new" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var deleted = await _factory.Services.GetRequiredService<HistoryCleaner>().CleanupAsync(CancellationToken.None);
        Assert.Equal(1, deleted);

        using var check = _factory.Services.CreateScope();
        var remaining = await check.ServiceProvider.GetRequiredService<DevEchoDbContext>().History.Select(h => h.Path).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["/new"], remaining);
    }

    [Fact]
    public async Task Invalid_flows_are_rejected()
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows", new
        {
            name = "",
            method = "POST",
            pathTemplate = "/admin/sneaky",
            branches = new object[]
            {
                new { name = "", conditions = new[] { Condition("header", "", "equals", "x") }, processors = new[] { Body("{{ if }}") } },
            },
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsObject();
        Assert.True(errors.ContainsKey("name"));
        Assert.True(errors.ContainsKey("pathTemplate"));
        Assert.True(errors.ContainsKey("branches[0].name"));
        Assert.True(errors.ContainsKey("branches[0].conditions[0]"));
        Assert.True(errors.ContainsKey("branches[0].processors"));
        Assert.True(errors.ContainsKey("branches[0].processors[0].template"));

    }

    [Fact]
    public async Task Admin_path_is_configurable()
    {
        using var factory = new DevEchoFactory { AdminPath = "/_devecho" };
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/_devecho/api/processors", TestContext.Current.CancellationToken)).StatusCode);

        // /admin is now an ordinary mock path.
        var unmatched = await client.GetAsync("/admin/api/processors", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unmatched.StatusCode);
        Assert.True(unmatched.Headers.Contains("X-DevEcho-Unmatched"));
    }

    [Fact]
    public async Task Web_ui_is_served_under_the_admin_path()
    {
        using var factory = new DevEchoFactory { AdminPath = "/_devecho" };
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var bare = await client.GetAsync("/_devecho", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, bare.StatusCode);
        Assert.Equal("/_devecho/", bare.Headers.Location!.OriginalString);

        // The index page and any client-side route get index.html, with <base> pointing at the admin path.
        foreach (var path in new[] { "/_devecho/", "/_devecho/history/12" })
        {
            var page = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("<base href=\"/_devecho/\" />", await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var asset = await client.GetAsync("/_devecho/assets/app.js", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal("console.log('ui')", await asset.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // Unknown API routes and missing files under the admin path are 404s, never mocks or the UI.
        var missingApi = await client.GetAsync("/_devecho/api/nope", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missingApi.StatusCode);
        Assert.False(missingApi.Headers.Contains("X-DevEcho-Unmatched"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/_devecho/assets/missing.js", TestContext.Current.CancellationToken)).StatusCode);
        Assert.False((await client.PostAsync("/_devecho/anything", null, TestContext.Current.CancellationToken)).Headers.Contains("X-DevEcho-Unmatched"));
    }

    [Fact]
    public async Task Root_redirects_to_the_admin_ui_when_enabled_and_cannot_be_a_flow()
    {
        using var factory = new DevEchoFactory { RedirectRootToAdmin = true };
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var root = await client.GetAsync("/?x=1", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal("/admin/", root.Headers.Location!.OriginalString);

        var rejected = await client.PostAsJsonAsync("/admin/api/flows", Flow("Root", "GET", "/", CatchAll(Status())), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("RedirectRootToAdmin", await rejected.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // Other paths are still mocks.
        await client.CreateFlowAsync(Flow("Other", "GET", "/ping", CatchAll(Status("204"))));
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/ping", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Root_can_be_a_flow_when_the_redirect_is_off()
    {
        await _client.CreateFlowAsync(Flow("Root", "GET", "/", CatchAll(Status("202"))));
        Assert.Equal(HttpStatusCode.Accepted, (await _client.GetAsync("/", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/Admin/x")]
    [InlineData("admin/{id}")]
    public async Task Paths_under_the_admin_path_cannot_be_flows(string path)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Sneaky", "GET", path, CatchAll(Status())), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsObject().ContainsKey("pathTemplate"));
    }

    [Fact]
    public async Task Updating_a_flow_takes_effect_immediately()
    {
        var flow = await _client.CreateFlowAsync(Flow("Version", "GET", "/version", Branch("Default", null, Status(), Body("v1"))));
        Assert.Equal("v1", await _client.GetStringAsync("/version", TestContext.Current.CancellationToken));

        var update = await _client.PutAsJsonAsync($"/admin/api/flows/{flow.Id}", Flow("Version", "GET", "/version", Branch("Default", null, Status(), Body("v2"))), cancellationToken: TestContext.Current.CancellationToken);
        update.EnsureSuccessStatusCode();
        Assert.Equal("v2", await _client.GetStringAsync("/version", TestContext.Current.CancellationToken));

        var copy = await _client.PostAsync($"/admin/api/flows/{flow.Id}/duplicate", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);

        (await _client.DeleteAsync($"/admin/api/flows/{flow.Id}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/version", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Test_endpoint_runs_an_unsaved_flow_without_recording_history()
    {
        var flow = Flow("Draft", "POST", "/api/users/{id}",
            Branch("Admin", [Condition("header", "X-Role", "equals", "admin")], Status("200"),
                Body("{\"id\": \"{{ request.route.id }}\", \"name\": {{ to_json request.json.name }}, \"page\": \"{{ request.query.page }}\"}", "application/json")),
            CatchAll(Status("403")));

        var response = await _client.PostAsJsonAsync("/admin/api/flows/test", new
        {
            flow,
            request = new
            {
                method = "POST",
                path = "/api/users/42?page=3",
                headers = new[] { new { name = "X-Role", value = "admin" }, new { name = "Content-Type", value = "application/json" } },
                body = "{\"name\":\"Ada\"}",
            },
        }, cancellationToken: TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, body);
        var result = JsonNode.Parse(body)!;
        Assert.True((bool)result["methodMatched"]!);
        Assert.True((bool)result["pathMatched"]!);
        Assert.Equal("Admin", (string?)result["branchName"]);
        Assert.Equal(0, (int?)result["branchIndex"]);
        Assert.Equal(200, (int)result["statusCode"]!);
        var json = JsonNode.Parse((string)result["body"]!)!;
        Assert.Equal("42", (string?)json["id"]);
        Assert.Equal("Ada", (string?)json["name"]);
        Assert.Equal("3", (string?)json["page"]);
        Assert.Equal(2, result["steps"]!.AsArray().Count);

        var other = await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request = new { method = "POST", path = "/api/users/1" } }, cancellationToken: TestContext.Current.CancellationToken);
        var otherResult = JsonNode.Parse(await other.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(403, (int)otherResult["statusCode"]!);
        Assert.Equal("Catch-all", (string?)otherResult["branchName"]);
        Assert.Equal(1, (int?)otherResult["branchIndex"]);

        var wrongPath = await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request = new { method = "GET", path = "/nope" } }, cancellationToken: TestContext.Current.CancellationToken);
        var wrongResult = JsonNode.Parse(await wrongPath.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.False((bool)wrongResult["methodMatched"]!);
        Assert.False((bool)wrongResult["pathMatched"]!);
        Assert.Equal(404, (int)wrongResult["statusCode"]!);

        await Task.Delay(300, TestContext.Current.CancellationToken);
        var history = await _client.GetFromJsonAsync<HistoryPageDto>("/admin/api/history", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(history!.Items);
        Assert.Empty((await _client.GetFromJsonAsync<FlowDto[]>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!);
    }

    [Theory]
    [InlineData(500, 0, 500, 500)]
    [InlineData(500, 20, 400, 600)]
    [InlineData(1000, 100, 0, 2000)]
    public void Delay_stays_within_the_random_margin(int ms, double margin, double min, double max)
    {
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            var delay = DelayProcessor.ComputeDelay(new DelaySettings { Milliseconds = ms, RandomMarginPercent = margin }, random);
            Assert.InRange(delay.TotalMilliseconds, min, max);
        }
    }
}
