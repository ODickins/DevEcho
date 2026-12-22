using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Our text helpers, the function list behind the editor's picker, and previews outside a Scriban body.</summary>
public sealed class TemplateFunctionTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public TemplateFunctionTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private Task<JsonObject> RenderAsync(string template, bool expression = false, string contentType = "text/plain") =>
        PostAsync("/admin/api/templates/render", new { template, contentType, expression });

    private async Task<JsonObject> PostAsync(string url, object body)
    {
        var response = await _client.PostAsJsonAsync(url, body, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!.AsObject();
    }

    private Task<JsonObject> PreviewAsync(string type, object settings, string field, string template, bool expression = false)
    {
        var branch = Branch("Default", null, Status(), Step(type, settings));
        return PostAsync("/admin/api/templates/preview", new
        {
            flow = new { name = "Orders", method = "POST", pathTemplate = "/orders/{id}", enabled = true, priority = 0, branches = new[] { branch } },
            branch,
            processorIndex = 1,
            template,
            field,
            expression,
        });
    }

    [Theory]
    [InlineData("""{{ "07700 900\t123\n" | remove_whitespace }}""", "07700900123")]
    [InlineData("""{{ to_json "07700 900 123" | remove_whitespace }}""", "\"07700900123\"")]
    [InlineData("""{{ "07700 900 123" | remove_whitespace | to_json }}""", "\"07700900123\"")]
    [InlineData("""{{ to_json "a\n b" | remove_whitespace }}""", "\"ab\"")]
    [InlineData("""{{ "  hello world " | trim }}""", "hello world")]
    [InlineData("""{{ to_json "  say \"hi\" " | trim }}""", "\"say \\\"hi\\\"\"")]
    [InlineData("""{{ 42 | trim | to_json }} {{ null | trim | to_json }}""", "42 null")]
    [InlineData("""{{ "\"a\" b \"c\"" | remove_whitespace }}""", "\"a\"b\"c\"")]
    public async Task Text_helpers_take_whitespace_out(string template, string expected)
    {
        var check = await RenderAsync(template);
        Assert.Null((string?)check["renderError"]);
        Assert.Equal(expected, (string?)check["output"]);
    }

    [Fact]
    public async Task A_fake_phone_number_can_be_written_without_spaces()
    {
        var check = await RenderAsync("{{ to_json fake.phone.phone_number | remove_whitespace }}");
        Assert.Matches("^\"[^\\s\"]+\"$", (string?)check["output"]);
    }

    [Fact]
    public async Task The_function_list_has_ours_and_Scribans_with_docs()
    {
        var list = await _client.GetFromJsonAsync<JsonArray>("/admin/api/templates/functions", TestContext.Current.CancellationToken);
        var byName = list!.ToDictionary(f => (string)f!["name"]!, f => f!.AsObject());

        Assert.Equal("Common", (string?)byName["remove_whitespace"]["group"]);
        var replace = byName["string.replace"];
        Assert.Contains("Replaces all occurrences", (string?)replace["summary"]);
        Assert.Contains("string.replace \"world\" \"buddy\"", (string?)replace["example"]);
        Assert.Equal(["text", "match", "replace"], replace["parameters"]!.AsArray().Select(p => (string)p!["name"]!));
        // Two overloads, and only one has the example.
        Assert.Contains("string.split", (string?)byName["string.split"]["example"]);
        Assert.All(byName.Values, f => Assert.False(string.IsNullOrWhiteSpace((string?)f["summary"]), $"{f["name"]} has no summary"));
        Assert.All(byName.Values, f => Assert.True(((string)f["summary"]!).Length < 400, $"{f["name"]} has a very long summary"));
    }

    [Fact]
    public async Task Our_examples_give_the_output_they_say()
    {
        var ours = TemplateFunctions.Catalogue.Where(f => f.Output is not null
            && (!f.Name.Contains('.') || f.Name is "xml.escape" or "xml.cdata" or "date.parse" or "html.url_escape")).ToList();
        Assert.True(ours.Count >= 8);
        foreach (var function in ours)
        {
            var check = await RenderAsync(function.Example!);
            Assert.Equal(function.Output, (string?)check["output"]);
        }
    }

    [Fact]
    public async Task An_expression_shows_its_value_as_json()
    {
        Assert.Equal("3", (string?)(await RenderAsync("[1, 2, 3] | array.size", expression: true))["output"]);
        Assert.Equal("\"AB\"", (string?)(await RenderAsync("\"ab\" | string.upcase", expression: true))["output"]);

        var preview = await PreviewAsync("set-variables", new { variables = new[] { new { name = "id", value = "" } } }, "variables.value", "request.route.id", expression: true);
        Assert.Equal("\"sample\"", (string?)preview["check"]!["output"]);
    }

    [Theory]
    [InlineData("async-job", "acceptedBody", "{{ job.id }}")]
    [InlineData("async-job", "pendingBody", "{{ job.progress }}")]
    [InlineData("websocket", "rules.reply", "{{ message.json.type }}")]
    [InlineData("websocket", "intervalMessage", "{{ tick }}")]
    [InlineData("validate-request", "failureBody", "{{ validation.errors | to_json }}")]
    [InlineData("oauth-server", "claims.value", "{{ oauth.subject }}")]
    [InlineData("rate-limit", "body", "{{ vars.rate_limit.retry_after }}")]
    [InlineData("server-sent-events", "events.data", "{{ vars.event_number }}")]
    public async Task Names_only_one_setting_sees_have_sample_values(string type, string field, string template)
    {
        var preview = await PreviewAsync(type, new { }, field, template);
        Assert.False(string.IsNullOrEmpty((string?)preview["check"]!["output"]));
        Assert.Empty(preview["check"]!["missing"]!.AsArray());
    }

    [Fact]
    public async Task Rendering_a_template_never_writes_to_a_store()
    {
        await RenderAsync("{{ store.set \"orders\" \"1\" \"status\" \"paid\" }}{{ store.orders[\"1\"].status }}");
        Assert.Empty((await _client.GetFromJsonAsync<JsonArray>("/admin/api/stores", TestContext.Current.CancellationToken))!);
    }

    /// <summary>A text field that says it takes Scriban, or starts with a template, must offer the template editor.</summary>
    [Fact]
    public void Text_fields_that_take_templates_are_marked()
    {
        var fields = _factory.Services.GetServices<IProcessor>()
            .SelectMany(p => p.Fields.Concat(p.Fields.SelectMany(f => f.Columns ?? [])).Select(f => (Processor: p.Type, Field: f)))
            .Where(f => f.Field.Kind == ProcessorFieldKinds.Text)
            .ToList();

        Assert.NotEmpty(fields);
        Assert.All(fields, f =>
        {
            var says = $"{f.Field.Label} {f.Field.Help} {f.Field.Default}";
            if (says.Contains("Scriban", StringComparison.Ordinal) || (f.Field.Default?.ToString().Contains("{{", StringComparison.Ordinal) ?? false))
            {
                Assert.True(f.Field.Scriban is not null, $"{f.Processor}.{f.Field.Key} takes a template but isn't marked");
            }
        });
    }
}
