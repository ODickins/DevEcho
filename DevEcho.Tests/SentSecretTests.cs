using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Headers and values marked secret on steps that call other systems: they arrive, and show nowhere else.</summary>
public sealed class SentSecretTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    /// <summary>Made at run time, with characters that need escaping in URLs, JSON and forms.</summary>
    private readonly string _secret = $"k\"e&y/+{Guid.NewGuid():N}";

    public SentSecretTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The other system: answers with everything it was sent, and keeps it in vars for <see cref="ReceivedAsync"/>.</summary>
    private Task UpstreamAsync() => _client.CreateFlowAsync(Flow("Upstream", "ANY", "/up/{*rest}", CatchAll(
        new { statusCode = "200", headers = new[] { new { name = "X-Echo", value = "{{ request.headers[\"x-api-key\"] }}" } } },
        Body("{\"key\": {{ to_json request.headers[\"x-api-key\"] }}, \"body\": {{ to_json request.body }}, \"query\": {{ to_json request.query }}, \"path\": {{ to_json request.path }}}", "application/json"))));

    private async Task<HistoryDetailDto> HistoryOfAsync(string search, string kind = "request")
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var page = (await _client.GetFromJsonAsync<HistoryPageDto>("/admin/api/history", Ct))!;
            if (page.Items.FirstOrDefault(i => i.Path.Contains(search, StringComparison.Ordinal) && i.Kind == kind) is { } item)
            {
                return (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{item.Id}", Ct))!;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException($"No {kind} for {search} in history.");
    }

    private static string Text(BodyDto body) => Encoding.UTF8.GetString(body.Data ?? []);

    /// <summary>All of an entry, with its bodies as text too: they travel as base64.</summary>
    private static string Shown(HistoryDetailDto entry) => JsonSerializer.Serialize(entry) + Text(entry.RequestBody) + Text(entry.ResponseBody);

    private void AssertHidden(string text)
    {
        Assert.DoesNotContain(_secret, text);
        Assert.DoesNotContain(_secret[^32..], text);
    }

    private object Webhook(string url = "http://localhost/up/a", object? value = null, string saveAs = "webhook") => Step("webhook", new
    {
        method = "POST", url, saveAs,
        headers = new[] { new { name = "X-Api-Key", value = value ?? _secret, secret = true } },
        body = "{}",
    });

    private async Task<(HttpStatusCode Status, string Body)> SaveAsync(Guid id, object flow)
    {
        var response = await _client.PutAsJsonAsync($"/admin/api/flows/{id}", flow, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_secret_header_arrives_and_shows_nowhere()
    {
        await UpstreamAsync();
        var flow = await _client.CreateFlowAsync(Flow("Caller", "GET", "/call", CatchAll(Status(), Webhook(),
            Body("{{ vars.webhook.body }} {{ vars.webhook.headers['X-Echo'] }}"))));
        var saved = await _client.GetStringAsync($"/admin/api/flows/{flow.Id}", Ct);
        AssertHidden(saved);
        Assert.Contains("enc:to:", saved);

        var answer = await _client.GetStringAsync("/call", Ct);
        Assert.Contains(OutgoingSecrets.Hidden, answer);
        AssertHidden(answer);
        var received = await HistoryOfAsync("/up/a");
        Assert.Equal(_secret, received.RequestHeaders!["X-Api-Key"]?.GetValue<string>());
        AssertHidden(Shown(await HistoryOfAsync("/call")));

        var export = await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { ids = new[] { flow.Id } }, Ct)).Content.ReadAsStringAsync(Ct);
        AssertHidden(export);
        Assert.DoesNotContain("enc:", export);
        Assert.Contains("{{ env.DEVECHO_CALLER_HEADERS_X_API_KEY }}", export);

        await using var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        AssertHidden(string.Join('\n', await db.FlowProcessors.Select(p => p.Settings).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Named_secrets_fill_the_url_and_body_and_are_escaped_for_each()
    {
        await UpstreamAsync();
        object Call(string type, string url, string body, string contentType, object? extra = null)
        {
            var settings = JsonSerializer.SerializeToNode(extra ?? new { })!.AsObject();
            settings["method"] = "POST";
            settings["url"] = url;
            settings["headers"] = JsonSerializer.SerializeToNode(new[] { new { name = "Content-Type", value = contentType }, new { name = "X-Api-Key", value = "Bearer {{ secrets.key }}" } });
            settings["body"] = body;
            settings["secrets"] = JsonSerializer.SerializeToNode(new[] { new { name = "key", value = _secret } });
            return Step(type, settings);
        }

        await _client.CreateFlowAsync(Flow("Json", "GET", "/do-json", CatchAll(Status(),
            Call("webhook", "http://localhost/up/json/{{ secrets.key }}/x?code={{ secrets.key }}", "{\"k\": \"{{ secrets.key }}\"}", "application/json"), Body("{{ to_json vars }}"))));
        AssertHidden(await _client.GetStringAsync("/do-json", Ct));
        var json = await HistoryOfAsync("/up/json");
        Assert.Equal($"Bearer {_secret}", json.RequestHeaders!["X-Api-Key"]?.GetValue<string>());
        Assert.Equal(_secret, (string?)JsonNode.Parse(Text(json.RequestBody))!["k"]);
        Assert.Contains("code=" + Uri.EscapeDataString(_secret), json.QueryString);
        AssertHidden(Shown(await HistoryOfAsync("/do-json")));

        await _client.CreateFlowAsync(Flow("Form", "GET", "/do-form", CatchAll(Status(),
            Call("callback-later", "http://localhost/up/form?code={{ secrets.key }}", "k={{ secrets.key }}", "application/x-www-form-urlencoded", new { delayMs = 0 }), Body("ok"))));
        await _client.GetStringAsync("/do-form", Ct);
        Assert.Equal("k=" + Uri.EscapeDataString(_secret), Text((await HistoryOfAsync("/up/form")).RequestBody));
        var callback = await HistoryOfAsync("/up/form", "callback");
        Assert.Equal(200, callback.StatusCode);
        Assert.Equal($"Bearer {OutgoingSecrets.Hidden}", callback.RequestHeaders!["X-Api-Key"]?.GetValue<string>());
        Assert.Contains(OutgoingSecrets.Hidden, Text(callback.RequestBody));
        AssertHidden(Shown(callback));
        AssertHidden(Shown(await HistoryOfAsync("/do-form")));
    }

    [Theory]
    [InlineData("proxy")]
    [InlineData("record-replay")]
    public async Task Proxies_add_secret_headers(string type)
    {
        await UpstreamAsync();
        await _client.CreateFlowAsync(Flow("Px", "GET", "/up2/{x}", CatchAll(Status(),
            Step(type, new { baseUrl = "http://localhost/up", headers = new[] { new { name = "X-Api-Key", value = _secret, secret = true } } }))));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/up2/z") { Headers = { { "X-Api-Key", "callers" } } };
        var response = await _client.SendAsync(request, Ct);
        AssertHidden(await response.Content.ReadAsStringAsync(Ct));
        AssertHidden(string.Join(' ', response.Headers.SelectMany(h => h.Value)));
        Assert.Equal(_secret, (await HistoryOfAsync("/up/up2/z")).RequestHeaders!["X-Api-Key"]?.GetValue<string>());
        AssertHidden(JsonSerializer.Serialize(await _client.GetFromJsonAsync<JsonNode>("/admin/api/stores", Ct)));
    }

    [Fact]
    public async Task A_stored_secret_stays_with_the_host_it_was_saved_for()
    {
        await UpstreamAsync();
        var flow = await _client.CreateFlowAsync(Flow("Caller", "GET", "/call", CatchAll(Status(), Webhook(), Body("{{ vars.webhook.error }}"))));
        var stored = (string)flow.Branches[0].Processors![1].Settings!["headers"]![0]!["value"]!;
        object With(object step) => Flow("Caller", "GET", "/call", CatchAll(Status(), step, Body("{{ vars.webhook.error }}")));

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(flow.Id, With(Webhook("http://LOCALHOST/up/other?x=1", stored)))).Status);
        foreach (var url in new[] { "http://evil.test/up/a", "https://localhost/up/a", "http://localhost:81/up", "http://localhost@evil.test/", "http://localhost{{ '.evil.test' }}/", "{{ request.query.u }}" })
        {
            var (status, body) = await SaveAsync(flow.Id, With(Webhook(url, stored)));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains("branches[0].processors[1].headers[0].value", body);
            Assert.Contains("Enter the secret again", body);
        }

        // Test takes unsaved flows, so it must refuse too.
        var test = await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow = With(Webhook("http://evil.test/", stored)), request = new { method = "GET", path = "/call" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, test.StatusCode);

        // The check as the step runs doesn't rely on the one at save.
        var protector = _factory.Services.GetRequiredService<SecretProtector>();
        Assert.Equal(_secret, protector.UnprotectFor(stored, "http://localhost"));
        Assert.Throws<DevEcho.Server.Processing.ProcessorException>(() => protector.UnprotectFor(stored, "http://evil.test"));
        // Secrets of other kinds of steps can't be moved into a header, nor the other way round.
        Assert.Throws<DevEcho.Server.Processing.ProcessorException>(() => protector.UnprotectFor(protector.Protect("x"), "http://localhost"));
        Assert.Throws<DevEcho.Server.Processing.ProcessorException>(() => protector.Unprotect(stored));
    }

    [Fact]
    public async Task Saving_says_what_is_wrong_with_secrets()
    {
        async Task<string> ProblemsAsync(object step) =>
            await (await _client.PostAsJsonAsync("/admin/api/flows/validate", Flow("V", "GET", "/v", CatchAll(Status(), step)), Ct)).Content.ReadAsStringAsync(Ct);
        object Named(string body, params object[] secrets) => Step("webhook", new { url = "http://a.test/", body, secrets });

        Assert.Contains("isn't filled in here", await ProblemsAsync(Webhook(value: "Bearer {{ vars.x }}")));
        Assert.Contains("Enter the secret value", await ProblemsAsync(Webhook(value: "")));
        Assert.Contains("\"valid\":true", await ProblemsAsync(Webhook(value: "{{ env.SOME_KEY }}")));
        Assert.Contains("no secret named other", await ProblemsAsync(Named("{{ secrets.other }}", new { name = "key", value = "v" })));
        Assert.Contains("already a secret named key", await ProblemsAsync(Named("", new { name = "key", value = "v" }, new { name = "key", value = "w" })));
        Assert.Contains("\"valid\":true", await ProblemsAsync(Named("{{ secrets.key }} {{ request.json.secrets.x }}", new { name = "key", value = "v" })));
        Assert.Contains("saved as a secret", await ProblemsAsync(Step("webhook", new { url = "http://a.test/", headers = new[] { new { name = "X", value = "enc:to:abc" } } })));
        var setup = Flow("V", "GET", "/v", CatchAll(new { statusCode = 200, headers = new[] { new { name = "X", value = "v", secret = true } } }));
        Assert.Contains("Only values we send to other systems", await (await _client.PostAsJsonAsync("/admin/api/flows/validate", setup, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Marking_a_header_secret_hides_it_in_earlier_versions_too()
    {
        object Plain(string body) => Flow("Old", "GET", "/old", CatchAll(Status(),
            Step("webhook", new { url = "http://localhost/up/v", headers = new[] { new { name = "X-Api-Key", value = _secret } } }), Body(body)));
        await UpstreamAsync();
        var flow = await _client.CreateFlowAsync(Plain("one"));
        await SaveAsync(flow.Id, Plain("two"));
        var (status, body) = await SaveAsync(flow.Id, Flow("Old", "GET", "/old", CatchAll(Status(), Webhook("http://localhost/up/v"), Body("three"))));
        Assert.True(status == HttpStatusCode.OK, body);

        var versions = (await _client.GetFromJsonAsync<FlowVersionsDto>($"/admin/api/flows/{flow.Id}/versions", Ct))!.Items;
        Assert.Equal(2, versions.Count);
        foreach (var version in versions)
        {
            var changes = await _client.GetStringAsync($"/admin/api/flows/{flow.Id}/versions/{version.Id}/changes", Ct);
            AssertHidden(changes);
            Assert.DoesNotContain("enc:", changes);
        }

        await using (var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct))
        {
            Assert.All(await db.FlowVersions.Select(v => v.Content).ToListAsync(Ct), content => AssertHidden(Encoding.UTF8.GetString(content)));
        }

        (await _client.PostAsync($"/admin/api/flows/{flow.Id}/versions/{versions[^1].Id}/restore", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("one", await _client.GetStringAsync("/old", Ct));
        Assert.Equal(_secret, (await HistoryOfAsync("/up/v")).RequestHeaders!["X-Api-Key"]?.GetValue<string>());
    }

    [Fact]
    public async Task Test_and_debug_and_the_template_helper_never_show_secrets()
    {
        await UpstreamAsync();
        var flow = Flow("T", "GET", "/t", CatchAll(Status(), Webhook(),
            Step("webhook", new
            {
                url = "http://localhost:1/x?c={{ secrets.key }}", saveAs = "second", body = "{{ vars.kept = secrets.key }}{{ secrets.key }}",
                secrets = new[] { new { name = "key", value = _secret } },
            }),
            Body("{{ vars.kept }} {{ vars.second.error }}")));
        var request = new { method = "GET", path = "/t" };
        AssertHidden(await (await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request }, Ct)).Content.ReadAsStringAsync(Ct));

        var parsed = JsonSerializer.SerializeToNode(flow)!;
        var preview = await (await _client.PostAsJsonAsync("/admin/api/templates/preview", new
        {
            flow = parsed, branch = parsed["branches"]![0]!.DeepClone(), processorIndex = 2, request, template = "{{ secrets.key }}", field = "body",
        }, Ct)).Content.ReadAsStringAsync(Ct);
        AssertHidden(preview);
        Assert.Equal(OutgoingSecrets.Hidden, (string?)JsonNode.Parse(preview)!["check"]!["output"]);
        Assert.Equal(OutgoingSecrets.Hidden, (string?)JsonNode.Parse(preview)!["state"]!["secrets"]!["key"]);
    }

    [Fact]
    public async Task A_message_to_our_inbox_shows_dots()
    {
        var flow = await _client.CreateFlowAsync(Flow("Q", "GET", "/q", CatchAll(Status(), Step("publish-message", new
        {
            deliverTo = "inbox", broker = "rabbitmq", routingKey = "orders", body = "{\"k\": \"{{ secrets.key }}\"}",
            properties = new[] { new { name = "token", value = _secret, secret = true } },
            secrets = new[] { new { name = "key", value = _secret } },
        }))));
        AssertHidden(JsonSerializer.Serialize(flow));
        await _client.GetAsync("/q", Ct);
        var list = await _client.GetFromJsonAsync<JsonNode>("/admin/api/messages", Ct);
        var message = await _client.GetStringAsync($"/admin/api/messages/{list!["items"]![0]!["id"]}", Ct);
        AssertHidden(message);
        Assert.Equal(OutgoingSecrets.Hidden, (string?)JsonNode.Parse((string)JsonNode.Parse(message)!["body"]!)!["k"]);
    }

    [Theory]
    [InlineData("https://Api.Test:8443/a?b", "https://api.test:8443")]
    [InlineData("https://api.test", "https://api.test")]
    [InlineData("https://api.test\\@evil.test/", "https://api.test")]
    [InlineData("https://{{ vars.h }}/a", "https://{{ vars.h }}/a")]
    [InlineData("{{ request.json.url }}", "{{ request.json.url }}")]
    [InlineData("https://api.test/{{ request.path }}", "https://api.test")]
    public void A_url_goes_to_its_origin(string url, string destination) => Assert.Equal(destination, OutgoingSecrets.UrlDestination(url));
}
