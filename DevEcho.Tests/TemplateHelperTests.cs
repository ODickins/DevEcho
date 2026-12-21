using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>The Scriban template helper: POST /admin/api/templates/preview.</summary>
public sealed class TemplateHelperTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public TemplateHelperTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static object FlowWith(object branch) => new { name = "Orders", method = "POST", pathTemplate = "/orders/{id}", enabled = true, priority = 0, branches = new[] { branch } };

    private async Task<JsonObject> PreviewAsync(object branch, int processorIndex, string? template = null, object? request = null, string contentType = "application/json")
    {
        var response = await _client.PostAsJsonAsync("/admin/api/templates/preview", new
        {
            flow = FlowWith(branch),
            branch,
            processorIndex,
            request,
            template,
            contentType,
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    private static object Request(string body) =>
        new { method = "POST", path = "/orders/42", headers = new[] { new { name = "Content-Type", value = "application/json" } }, body };

    [Fact]
    public async Task State_holds_what_the_steps_before_saved_and_where_it_came_from()
    {
        var branch = Branch("Default", null, Status(),
            Step("fake-data", new { saveAs = "items", shape = "list", count = 3, values = new[] { new { name = "name", kind = "commerce.productName" } } }),
            Step("set-variables", new { variables = new[] { new { name = "total", value = "73.5" } } }),
            Step("delay", new { milliseconds = 5000 }),
            Json("{}"));

        var watch = Stopwatch.StartNew();
        var result = await PreviewAsync(branch, processorIndex: 4, request: Request("{\"order_id\":\"A-1\"}"));
        watch.Stop();

        var state = result["state"]!;
        Assert.Equal("A-1", (string?)state["request"]!["json"]!["order_id"]);
        Assert.Equal("42", (string?)state["request"]!["route"]!["id"]);
        Assert.Equal(3, state["vars"]!["items"]!.AsArray().Count);
        Assert.NotNull((string?)state["vars"]!["items"]![0]!["name"]);
        Assert.Equal(73.5, (double)state["vars"]!["total"]!);
        Assert.Equal("Fake data", (string?)result["varSources"]!["items"]);
        Assert.Equal("Set variables", (string?)result["varSources"]!["total"]);
        Assert.Equal(4, result["steps"]!.AsArray().Count);
        Assert.Null(result["problem"]);
        Assert.Null(result["check"]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), "The Delay step should be skipped in previews.");
    }

    [Fact]
    public async Task A_loop_renders_valid_json_against_the_sample()
    {
        var branch = Branch("Default", null, Status(),
            Step("fake-data", new { saveAs = "items", shape = "list", count = 2, values = new[] { new { name = "name", kind = "commerce.productName" } } }),
            Json("{}"));
        const string template = """
            {
              "orderId": {{ to_json request.json.order_id }},
              "items": [
                {{~ for item in vars.items ~}}
                { "name": {{ to_json item.name }} }{{ if !for.last }},{{ end }}
                {{~ end ~}}
              ]
            }
            """;

        var result = await PreviewAsync(branch, 2, template, Request("{\"order_id\":\"A-1\"}"));

        var check = result["check"]!;
        Assert.Empty(check["parseErrors"]!.AsArray());
        Assert.Null(check["renderError"]);
        Assert.True((bool)check["isJson"]!, (string?)check["jsonError"]);
        var output = JsonNode.Parse((string)check["output"]!)!;
        Assert.Equal("A-1", (string?)output["orderId"]);
        Assert.Equal(2, output["items"]!.AsArray().Count);
        Assert.Empty(check["missing"]!.AsArray());
    }

    [Fact]
    public async Task Checks_report_missing_paths_bad_json_and_parse_errors_with_lines()
    {
        var branch = Branch("Default", null, Status(), Json("{}"));

        var missing = await PreviewAsync(branch, 1, "{\n  \"note\": {{ to_json (request.json.note ?? \"none\") }},\n  \"a\": {{ vars.nothing.here }}\n}", Request("{}"));
        var check = missing["check"]!;
        var paths = check["missing"]!.AsArray().Select(m => ((string)m!["path"]!, (int)m["line"]!)).ToList();
        Assert.Contains(("request.json.note", 2), paths);
        Assert.Contains(("vars.nothing.here", 3), paths);
        Assert.False((bool)check["isJson"]!);
        Assert.NotNull((string?)check["jsonError"]);

        var broken = await PreviewAsync(branch, 1, "{\n  \"a\": {{ if }}\n}", Request("{}"));
        var errors = broken["check"]!["parseErrors"]!.AsArray();
        Assert.NotEmpty(errors);
        Assert.Equal(2, (int)errors[0]!["line"]!);
        Assert.Null(broken["check"]!["output"]);
    }

    [Fact]
    public async Task Only_json_bodies_get_the_json_check()
    {
        var branch = Branch("Default", null, Status(), Json("{}"));
        const string template = "{ hello {{ request.method }}";

        var text = await PreviewAsync(branch, 1, template, Request("{}"), "text/plain");
        Assert.Equal("{ hello POST", (string?)text["check"]!["output"]);
        Assert.Null(text["check"]!["isJson"]);

        var json = await PreviewAsync(branch, 1, template, Request("{}"), "application/problem+json");
        Assert.False((bool)json["check"]!["isJson"]!);

        var unset = await PreviewAsync(branch, 1, template, Request("{}"), "");
        Assert.False((bool)unset["check"]!["isJson"]!);
    }

    [Fact]
    public async Task Previews_fake_outside_calls_and_never_save_store_changes()
    {
        var branch = Branch("Default", null, Status(),
            Step("webhook", new { url = "http://localhost/should-not-be-called", saveAs = "crm" }),
            Step("store", new { storeName = "counters", key = "orders", actions = new[] { new { action = "increment", field = "count", value = "1" } } }),
            Json("{}"));

        var result = await PreviewAsync(branch, 3, "{{ store.counters.orders.count }}", Request("{}"), "text/plain");

        Assert.True((bool)result["state"]!["vars"]!["crm"]!["faked"]!);
        Assert.Equal(1, (int)result["state"]!["store"]!["counters"]!["orders"]!["count"]!);
        Assert.Equal("1", (string?)result["check"]!["output"]);

        var stores = await _client.GetFromJsonAsync<JsonArray>("/admin/api/stores", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(stores!);

        var history = await _client.GetFromJsonAsync<HistoryPageDto>("/admin/api/history", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(history!.Items);
    }

    [Fact]
    public async Task A_step_that_stops_the_branch_is_reported()
    {
        var branch = Branch("Default", null, Status(),
            Step("validate-request", new { requiredHeaders = "X-Api-Key", onFailure = "stop", failureStatus = 400 }),
            Json("{}"));

        var result = await PreviewAsync(branch, 2, request: Request("{}"));

        Assert.Contains("stopped the branch", (string?)result["problem"]);
    }

    [Fact]
    public async Task Rejects_a_processor_outside_the_branch()
    {
        var branch = Branch("Default", null, Status());
        var response = await _client.PostAsJsonAsync("/admin/api/templates/preview", new { flow = FlowWith(branch), branch, processorIndex = 5 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static object Json(string template) => Body(template, "application/json");
}
