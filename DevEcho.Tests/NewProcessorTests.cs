using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing.Processors;
using Microsoft.AspNetCore.Mvc.Testing;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Paginate, Issue token, Verify signature, Slow stream, Server-sent events, Conditional response, Redirect, Capture upload, Expectations.</summary>
public sealed class NewProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public NewProcessorTests() => _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Paginate_returns_one_page_with_links()
    {
        await _client.CreateFlowAsync(Flow("Pages", "GET", "/items", CatchAll(Status(),
            Step("set-variables", new { variables = new[] { new { name = "items", value = "[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25]" } } }),
            Step("paginate", new { source = "vars.items", style = "page", defaultSize = 10, maxSize = 50, linkHeader = true, saveAs = "page" }),
            Body("{{ to_json vars.page.items }}|{{ vars.page.page }}/{{ vars.page.total_pages }}|{{ vars.page.next }}|{{ vars.page.previous }}"))));

        var response = await _client.GetAsync("/items?page=2&size=10", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("[11,12,13,14,15,16,17,18,19,20]|2/3|/items?page=3&size=10|/items?page=1&size=10", body);
        var link = string.Join(",", response.Headers.GetValues("Link"));
        Assert.Contains("</items?page=3&size=10>; rel=\"next\"", link);
        Assert.Contains("rel=\"last\"", link);

        Assert.StartsWith("[1,2,3,4,5,6,7,8,9,10]|1/3", await _client.GetStringAsync("/items", TestContext.Current.CancellationToken));
        Assert.StartsWith("[21,22,23,24,25]|3/3||", await _client.GetStringAsync("/items?page=3&size=10", TestContext.Current.CancellationToken));
        Assert.StartsWith("[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25]|1/1", await _client.GetStringAsync("/items?size=500", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Paginate_cursor_walks_the_whole_list()
    {
        await _client.CreateFlowAsync(Flow("Cursor", "GET", "/feed", CatchAll(Status(),
            Step("set-variables", new { variables = new[] { new { name = "items", value = "[\"a\",\"b\",\"c\",\"d\",\"e\"]" } } }),
            Step("paginate", new { source = "vars.items", style = "cursor", defaultSize = 2, maxSize = 10, linkHeader = false, saveAs = "page" }),
            Body("{ \"items\": {{ to_json vars.page.items }}, \"next\": {{ to_json vars.page.next_cursor }} }", "application/json"))));

        var seen = new List<string>();
        string? cursor = null;
        for (var i = 0; i < 5; i++)
        {
            var page = (await _client.GetFromJsonAsync<JsonObject>("/feed" + (cursor is null ? "" : $"?cursor={cursor}"), cancellationToken: TestContext.Current.CancellationToken))!;
            seen.AddRange(page["items"]!.AsArray().Select(x => (string)x!));
            cursor = (string?)page["next"];
            if (cursor is null)
            {
                break;
            }
        }

        Assert.Equal(["a", "b", "c", "d", "e"], seen);
        Assert.Equal(HttpStatusCode.InternalServerError, (await _client.GetAsync("/feed?cursor=nonsense", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Redirect_sends_status_and_location()
    {
        await _client.CreateFlowAsync(Flow("Old", "GET", "/old/{id}", CatchAll(Status(),
            Step("redirect", new { status = 301, location = "/new/{{ request.route.id }}" }))));
        var response = await _client.GetAsync("/old/42", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/new/42", response.Headers.Location!.OriginalString);

        var noLocation = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad", "GET", "/bad-redirect", CatchAll(Status(),
            Step("redirect", new { status = 302, location = "" }))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, noLocation.StatusCode);

        var twoWriters = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Two", "GET", "/two-writers", CatchAll(Status(),
            Body("x"), Step("redirect", new { status = 302, location = "/x" }))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, twoWriters.StatusCode);
    }

    [Fact]
    public async Task Conditional_response_answers_304_when_the_caller_has_the_latest()
    {
        await _client.CreateFlowAsync(Flow("Order", "GET", "/orders/1", CatchAll(Status(),
            Body("{ \"id\": 1 }", "application/json"),
            Step("conditional-response", new { etag = "auto", lastModified = "2026-01-02T03:04:05Z" }))));

        var first = await _client.GetAsync("/orders/1", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var etag = first.Headers.ETag!.Tag;
        Assert.Equal("Fri, 02 Jan 2026 03:04:05 GMT", first.Content.Headers.LastModified!.Value.ToString("R"));

        using var again = new HttpRequestMessage(HttpMethod.Get, "/orders/1");
        again.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(etag));
        var cached = await _client.SendAsync(again, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        using var since = new HttpRequestMessage(HttpMethod.Get, "/orders/1");
        since.Headers.IfModifiedSince = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.NotModified, (await _client.SendAsync(since, TestContext.Current.CancellationToken)).StatusCode);

        using var stale = new HttpRequestMessage(HttpMethod.Get, "/orders/1");
        stale.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"old\""));
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(stale, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Issued_tokens_pass_auth_check_with_the_same_secret()
    {
        foreach (var algorithm in new[] { "HS256", "HS512" })
        {
            await _client.CreateFlowAsync(Flow($"Login {algorithm}", "POST", $"/login-{algorithm}", CatchAll(Status(),
                Step("issue-token", new
                {
                    algorithm, secret = "short", subject = "{{ request.json.username }}", issuer = "devecho", expiresInSeconds = 600,
                    claims = new[] { new { name = "role", value = "admin" }, new { name = "level", value = "3" } }, saveAs = "token",
                }),
                Body("{ \"access_token\": \"{{ vars.token.access_token }}\", \"expires_in\": {{ vars.token.expires_in }} }", "application/json"))));
        }

        await _client.CreateFlowAsync(Flow("Me", "GET", "/me", CatchAll(Status(),
            Step("auth-check", new { mode = "jwt", signing = "hs256", secret = "short", issuer = "devecho", requireExpiry = true, onFailure = "401" }),
            Body("{{ vars.auth.subject }} {{ vars.auth.claims.role }} {{ vars.auth.claims.level }}"))));

        foreach (var algorithm in new[] { "HS256", "HS512" })
        {
            var login = (await (await _client.PostAsJsonAsync($"/login-{algorithm}", new { username = "oli" }, cancellationToken: TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
            Assert.Equal(600, (int)login["expires_in"]!);
            using var me = new HttpRequestMessage(HttpMethod.Get, "/me");
            me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (string)login["access_token"]!);
            var answer = await _client.SendAsync(me, TestContext.Current.CancellationToken);
            Assert.True(answer.IsSuccessStatusCode, $"{algorithm}: {await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
            Assert.Equal("oli admin 3", await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/me", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Verify_signature_checks_github_and_stripe_style_headers()
    {
        await _client.CreateFlowAsync(Flow("GitHub", "POST", "/hooks/github", CatchAll(Status(),
            Step("verify-signature", new { style = "github", secret = "s3cret", onFailure = "stop", failureStatus = 403 }), Body("ok"))));
        await _client.CreateFlowAsync(Flow("Stripe", "POST", "/hooks/stripe", CatchAll(Status(),
            Step("verify-signature", new { style = "stripe", secret = "whsec", toleranceSeconds = 300, onFailure = "stop", failureStatus = 400 }), Body("ok"))));

        const string body = "{\"action\":\"opened\"}";
        var github = Convert.ToHexStringLower(VerifySignatureProcessor.Hmac("sha256", "s3cret", Encoding.UTF8.GetBytes(body)));
        Assert.Equal(HttpStatusCode.OK, (await Post("/hooks/github", body, ("X-Hub-Signature-256", "sha256=" + github))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/hooks/github", body, ("X-Hub-Signature-256", "sha256=" + new string('0', 64)))).StatusCode);
        var missing = await Post("/hooks/github", body);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Contains("Missing X-Hub-Signature-256", await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var stripe = Convert.ToHexStringLower(VerifySignatureProcessor.Hmac("sha256", "whsec", Encoding.UTF8.GetBytes($"{now}.{body}")));
        Assert.Equal(HttpStatusCode.OK, (await Post("/hooks/stripe", body, ("Stripe-Signature", $"t={now},v1={stripe}"))).StatusCode);
        var old = now - 3600;
        var oldSig = Convert.ToHexStringLower(VerifySignatureProcessor.Hmac("sha256", "whsec", Encoding.UTF8.GetBytes($"{old}.{body}")));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/hooks/stripe", body, ("Stripe-Signature", $"t={old},v1={oldSig}"))).StatusCode);
    }

    private async Task<HttpResponseMessage> Post(string path, string body, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task Slow_stream_sends_the_whole_body_in_timed_pieces()
    {
        await _client.CreateFlowAsync(Flow("Slow", "GET", "/slow", CatchAll(Status(),
            Step("slow-stream", new { template = "abcdefghij", contentType = "text/plain", chunkSize = 4, delayMs = 60, firstByteDelayMs = 0 }))));
        var watch = Stopwatch.StartNew();
        Assert.Equal("abcdefghij", await _client.GetStringAsync("/slow", TestContext.Current.CancellationToken));
        Assert.True(watch.ElapsedMilliseconds >= 100, $"Took only {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Server_sent_events_stream_each_event()
    {
        await _client.CreateFlowAsync(Flow("Events", "GET", "/events", CatchAll(Status(),
            Step("server-sent-events", new
            {
                events = new object[]
                {
                    new { @event = "status", data = "{ \"n\": {{ vars.event_number }} }", id = "", delayMs = 10 },
                    new { @event = "", data = "line1\nline2", id = "x-{{ vars.repeat_number }}", delayMs = 10 },
                },
                repeat = 2,
                retryMs = 3000,
                afterLast = "close",
            }))));
        var response = await _client.GetAsync("/events", TestContext.Current.CancellationToken);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "retry: 3000\n\n"
            + "event: status\nid: 1\ndata: { \"n\": 1 }\n\n"
            + "id: x-1\ndata: line1\ndata: line2\n\n"
            + "event: status\nid: 3\ndata: { \"n\": 3 }\n\n"
            + "id: x-2\ndata: line1\ndata: line2\n\n",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Capture_upload_keeps_files_to_download_later()
    {
        await _client.CreateFlowAsync(Flow("Upload", "POST", "/upload", CatchAll(Status(),
            Step("capture-upload", new { bucket = "docs", what = "files", saveAs = "uploads" }),
            Body("{{ vars.uploads.size }} {{ vars.uploads[0].file_name }}"))));

        using var form = new MultipartFormDataContent
        {
            { new StringContent("just text"), "note" },
            { new ByteArrayContent([1, 2, 3, 4]) { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } }, "file", "report.pdf" },
        };
        var response = await _client.PostAsync("/upload", form, TestContext.Current.CancellationToken);
        Assert.Equal("1 report.pdf", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var kept = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/uploads?bucket=docs", cancellationToken: TestContext.Current.CancellationToken))!;
        var upload = Assert.Single(kept)!;
        Assert.Equal("report.pdf", (string)upload["fileName"]!);
        Assert.Equal("file", (string)upload["fieldName"]!);
        Assert.Equal(4, (int)upload["size"]!);

        var content = await _client.GetAsync($"/admin/api/uploads/{upload["id"]}/content", TestContext.Current.CancellationToken);
        Assert.Equal("application/pdf", content.Content.Headers.ContentType!.MediaType);
        Assert.Equal([1, 2, 3, 4], await content.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        await _client.DeleteAsync("/admin/api/uploads?bucket=docs", TestContext.Current.CancellationToken);
        Assert.Empty((await _client.GetFromJsonAsync<JsonArray>("/admin/api/uploads?bucket=docs", cancellationToken: TestContext.Current.CancellationToken))!);
    }

    [Fact]
    public async Task Expectations_count_calls_and_verify_answers_417_when_wrong()
    {
        await _client.CreateFlowAsync(Flow("SMS", "POST", "/sms", CatchAll(Status(),
            Step("expectations", new { name = "sms-sent", value = "{{ request.json.to }}" }), Body("ok"))));
        await _client.PostAsJsonAsync("/sms", new { to = "111" }, cancellationToken: TestContext.Current.CancellationToken);
        await _client.PostAsJsonAsync("/sms", new { to = "111" }, cancellationToken: TestContext.Current.CancellationToken);
        await _client.PostAsJsonAsync("/sms", new { to = "222" }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/admin/api/expectations/sms-sent/verify?times=3", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/admin/api/expectations/sms-sent/verify?times=2&value=111", TestContext.Current.CancellationToken)).StatusCode);
        var wrong = await _client.GetAsync("/admin/api/expectations/sms-sent/verify?atMost=2", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ExpectationFailed, wrong.StatusCode);
        Assert.Contains("called 3", await wrong.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/admin/api/expectations/sms-sent/verify", TestContext.Current.CancellationToken)).StatusCode);

        var detail = (await _client.GetFromJsonAsync<JsonObject>("/admin/api/expectations/sms-sent", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(3, (int)detail["count"]!);
        Assert.Equal("222", (string)detail["calls"]![0]!["value"]!);

        await _client.DeleteAsync("/admin/api/expectations/sms-sent", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ExpectationFailed, (await _client.GetAsync("/admin/api/expectations/sms-sent/verify?atLeast=1", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task No_content_answers_never_carry_a_body()
    {
        await _client.CreateFlowAsync(Flow("Empty", "DELETE", "/things/1", CatchAll(Status("204"), Body("this should not be sent"))));
        var response = await _client.DeleteAsync("/things/1", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var interim = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Interim", "GET", "/interim", CatchAll(Status("199"))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, interim.StatusCode);
    }

    [Fact]
    public async Task Health_probes_live_under_the_admin_path()
    {
        foreach (var probe in new[] { "startup", "ready", "live" })
        {
            var response = await _client.GetAsync($"/admin/health/{probe}", TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{probe}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
            var body = (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
            Assert.Equal("Healthy", (string)body["status"]!);
        }

        var startup = (await _client.GetFromJsonAsync<JsonObject>("/admin/health/startup", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Contains("every migration is applied", (string)startup["checks"]!["database"]!["description"]!);
        Assert.True(new DevEcho.Server.DevEchoOptions().RedirectRootToAdmin, "Forwarding / to the admin UI is on unless turned off.");
    }
}
