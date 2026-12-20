using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;

namespace DevEcho.Tests;

internal static class TestHelpers
{
    public static async Task<FlowDto> CreateFlowAsync(this HttpClient client, object flow, string adminPath = "/admin")
    {
        var response = await client.PostAsJsonAsync($"{adminPath}/api/flows", flow);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return (await response.Content.ReadFromJsonAsync<FlowDto>())!;
    }

    public static async Task<HistoryPageDto> WaitForHistoryAsync(this HttpClient client, int expectedCount, string query = "")
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var page = (await client.GetFromJsonAsync<HistoryPageDto>($"/admin/api/history{query}"))!;
            if (page.Items.Count >= expectedCount)
            {
                return page;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"History never reached {expectedCount} entries.");
    }

    public static object Flow(string name, string method, string path, params object[] branches) =>
        new { name, method, pathTemplate = path, enabled = true, priority = 0, branches };

    /// <summary>A branch whose processor list starts with Response Setup, as the API requires.</summary>
    public static object Branch(string name, object[]? conditions, object responseSetup, params object[] processors) =>
        new
        {
            name,
            enabled = true,
            isCatchAll = false,
            conditions = conditions ?? [],
            processors = new[] { Step("response-setup", responseSetup) }.Concat(processors).ToArray(),
        };

    /// <summary>A disabled Catch-all, so unmatched requests fall through to other flows / 404.</summary>
    public static object DisabledCatchAll() =>
        new { name = "Catch-all", enabled = false, isCatchAll = true, conditions = Array.Empty<object>(), processors = new[] { Step("response-setup", Status()) } };

    public static object CatchAll(object responseSetup, params object[] processors) =>
        new
        {
            name = "Catch-all",
            enabled = true,
            isCatchAll = true,
            conditions = Array.Empty<object>(),
            processors = new[] { Step("response-setup", responseSetup) }.Concat(processors).ToArray(),
        };

    public static object Condition(string source, string? key, string @operator, string? value = null) =>
        new { source, key, @operator, value };

    public static object Step(string type, object settings) =>
        new { type, enabled = true, settings = JsonNode.Parse(JsonSerializer.Serialize(settings)) };

    public static object Body(string template, string contentType = "text/plain") =>
        Step("scriban-body", new { template, contentType });

    public static object Status(string statusCode = "200") => new { statusCode };
}
