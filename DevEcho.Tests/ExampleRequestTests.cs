using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>A flow's example request: kept with the flow and its export, and rendered (fake data) for Test and cURL.</summary>
public sealed class ExampleRequestTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public ExampleRequestTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static readonly TestRequestDto Example = new("POST", "/orders?source=test",
        [new KeyValueDto("page", "1")],
        [new KeyValueDto("Authorization", "Bearer {{ 'abc' | string.upcase }}"), new KeyValueDto("Content-Type", "application/json")],
        "{ \"email\": \"{{ fake.email }}\", \"id\": \"{{ fake.uuid }}\" }");

    private static JsonObject WithExample(object flow, TestRequestDto? example)
    {
        var json = JsonSerializer.SerializeToNode(flow, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        json["exampleRequest"] = example is null ? null : JsonSerializer.SerializeToNode(example, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return json;
    }

    [Fact]
    public async Task The_example_is_saved_duplicated_and_exported_with_the_flow()
    {
        var created = await _client.CreateFlowAsync(WithExample(Flow("Orders", "POST", "/orders", CatchAll(Status(), Body("ok"))), Example));
        Assert.Equal(Example.Body, created.ExampleRequest!.Body);
        Assert.Equal("Bearer {{ 'abc' | string.upcase }}", created.ExampleRequest.Headers![0].Value);

        var copy = await _client.PostAsync($"/admin/api/flows/{created.Id}/duplicate", null, TestContext.Current.CancellationToken);
        var copied = await copy.Content.ReadFromJsonAsync<FlowDto>(TestContext.Current.CancellationToken);
        Assert.Equal(Example.Body, copied!.ExampleRequest!.Body);

        var export = await _client.PostAsJsonAsync("/admin/api/flows/export", new { ids = new[] { created.Id } }, TestContext.Current.CancellationToken);
        var text = await export.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("{{ fake.email }}", text, StringComparison.Ordinal);
        Assert.Contains("exampleRequest", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_example_is_not_kept()
    {
        var created = await _client.CreateFlowAsync(WithExample(Flow("Empty", "GET", "/empty", CatchAll(Status(), Body("ok"))),
            new TestRequestDto("GET", "", [], [], null)));
        Assert.Null(created.ExampleRequest);
    }

    [Fact]
    public async Task Rendering_fills_in_templates_and_fake_data_each_time()
    {
        var first = await RenderAsync(Example);
        var second = await RenderAsync(Example);

        Assert.Equal("Bearer ABC", first.Headers![0].Value);
        Assert.Equal("/orders?source=test", first.Path);
        var a = JsonNode.Parse(first.Body!)!;
        var b = JsonNode.Parse(second.Body!)!;
        Assert.Contains('@', a["email"]!.GetValue<string>());
        Assert.NotEqual(a["id"]!.GetValue<string>(), b["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_broken_template_in_the_example_is_reported_on_save_and_render()
    {
        var broken = Example with { Body = "{{ if }}" };
        var save = await _client.PostAsJsonAsync("/admin/api/flows",
            WithExample(Flow("Broken", "POST", "/broken", CatchAll(Status(), Body("ok"))), broken), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        Assert.Contains("exampleRequest.body", await save.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var render = await _client.PostAsJsonAsync("/admin/api/flows/example", broken, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, render.StatusCode);
    }

    [Fact]
    public async Task Templates_in_a_url_encoded_form_body_are_filled_in_and_encoded_again()
    {
        var form = Example with
        {
            Headers = [new KeyValueDto("Content-Type", "application/x-www-form-urlencoded")],
            Body = "To=%7B%7B+fake.email+%7D%7D&Text=%7B%7B+%22a+%26+b%22+%7D%7D&From=%2B4477",
        };

        var rendered = await RenderAsync(form);

        var parts = rendered.Body!.Split('&');
        Assert.Equal(3, parts.Length);
        Assert.Contains("%40", parts[0], StringComparison.Ordinal);
        Assert.Equal("Text=a+%26+b", parts[1]);
        Assert.Equal("From=%2B4477", parts[2]);
    }

    private async Task<TestRequestDto> RenderAsync(TestRequestDto example)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/example", example, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonSerializer.Deserialize<TestRequestDto>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}
