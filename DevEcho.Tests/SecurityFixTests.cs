using System.Net;
using System.Net.Http.Json;
using System.Text;
using DevEcho.Server;
using DevEcho.Server.Admin;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Traffic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Fixes from the 2026-12-20 code review.</summary>
public sealed class SecurityFixTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public SecurityFixTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Admin_refuses_unknown_hosts_but_mocks_still_answer()
    {
        using var rebound = new HttpRequestMessage(HttpMethod.Get, "/admin/api/flows");
        rebound.Headers.Host = "attacker.example";
        var refused = await _client.SendAsync(rebound, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("errorMessage", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        using var local = new HttpRequestMessage(HttpMethod.Get, "/admin/api/flows");
        local.Headers.Host = "127.0.0.1";
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(local, TestContext.Current.CancellationToken)).StatusCode);

        // Health stays reachable for probes that use a service name.
        using var health = new HttpRequestMessage(HttpMethod.Get, "/admin/health");
        health.Headers.Host = "devecho-service";
        Assert.NotEqual(HttpStatusCode.Forbidden, (await _client.SendAsync(health, TestContext.Current.CancellationToken)).StatusCode);

        // Mocks are not under the admin path, so any host reaches them.
        using var mock = new HttpRequestMessage(HttpMethod.Get, "/anything");
        mock.Headers.Host = "attacker.example";
        Assert.NotEqual(HttpStatusCode.Forbidden, (await _client.SendAsync(mock, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Admin_refuses_cross_site_changes_but_not_scripts()
    {
        using var crossSite = new HttpRequestMessage(HttpMethod.Delete, "/admin/api/history");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(crossSite, TestContext.Current.CancellationToken)).StatusCode);

        using var otherOrigin = new HttpRequestMessage(HttpMethod.Delete, "/admin/api/history");
        otherOrigin.Headers.Add("Origin", "https://attacker.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(otherOrigin, TestContext.Current.CancellationToken)).StatusCode);

        using var sameOrigin = new HttpRequestMessage(HttpMethod.Delete, "/admin/api/history");
        sameOrigin.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(sameOrigin, TestContext.Current.CancellationToken)).StatusCode);

        // curl, PowerShell and Postman send neither header.
        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync("/admin/api/history", TestContext.Current.CancellationToken)).StatusCode);

        // Reads are never refused.
        using var read = new HttpRequestMessage(HttpMethod.Get, "/admin/api/flows");
        read.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(read, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Admin_api_answers_carry_a_sandbox_policy()
    {
        var response = await _client.GetAsync("/admin/api/flows", TestContext.Current.CancellationToken);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("application/pdf", true)]
    [InlineData("text/plain; charset=utf-8", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData("application/xhtml+xml", false)]
    [InlineData("text/xml", false)]
    [InlineData(null, false)]
    public void Only_passive_types_are_shown_inline(string? contentType, bool inline) =>
        Assert.Equal(inline, AdminGuard.IsSafeInline(contentType));

    [Fact]
    public async Task Mock_pages_are_sandboxed()
    {
        await _client.CreateFlowAsync(Flow("Page", "GET", "/page", CatchAll(
            Status(),
            Body("<script>fetch('/admin/api/flows')</script>", "text/html"))));

        var response = await _client.GetAsync("/page", TestContext.Current.CancellationToken);
        Assert.StartsWith("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("https://api.test/v1", "/orders/a%3Fb", "", "https://api.test/v1/orders/a%3Fb")]
    [InlineData("https://api.test/v1/", "orders", "?x=1", "https://api.test/v1/orders?x=1")]
    public void Proxy_keeps_the_path_under_the_base_url(string baseUrl, string path, string query, string expected) =>
        Assert.Equal(expected, ProxyProcessor.UpstreamUrl(baseUrl, path, query));

    [Theory]
    [InlineData("/../admin/api/flows")]
    [InlineData("/x/../../other")]
    public void Proxy_refuses_paths_that_climb_out(string path) =>
        Assert.Throws<ProcessorException>(() => ProxyProcessor.UpstreamUrl("https://api.test/v1", path, ""));

    [Theory]
    [InlineData("//evil.test/x")]
    [InlineData("/..%2F..%2Fother")]
    public void Proxy_keeps_odd_paths_on_the_upstream(string path) =>
        Assert.StartsWith("https://api.test/v1/", ProxyProcessor.UpstreamUrl("https://api.test/v1", path, ""));

    [Fact]
    public void Outbound_calls_never_reach_cloud_metadata_or_our_service_ports()
    {
        var rules = _factory.Services.GetRequiredService<NetworkRules>();
        Assert.NotNull(rules.Refuse(IPAddress.Parse("169.254.169.254"), 80));
        Assert.NotNull(rules.Refuse(IPAddress.Parse("100.100.100.200"), 80));
        Assert.Null(rules.Refuse(IPAddress.Parse("93.184.215.14"), 443));

        // Our SMTP port is off limits while the listener is on; with it off, the port may be someone else's server.
        using var withSmtp = new DevEchoFactory { SmtpEnabled = true };
        Assert.NotNull(withSmtp.Services.GetRequiredService<NetworkRules>().Refuse(IPAddress.Loopback, withSmtp.SmtpPort));
        Assert.Null(rules.Refuse(IPAddress.Loopback, _factory.SmtpPort));
    }

    [Fact]
    public async Task Paginate_survives_huge_page_numbers()
    {
        await _client.CreateFlowAsync(Flow("Pages", "GET", "/pages", CatchAll(
            Status(),
            Step("set-variables", new { variables = new[] { new { name = "items", value = "[1, 2, 3]" } } }),
            Step("paginate", new { source = "vars.items", style = "page" }),
            Body("{{ vars.page.items | array.size }}"))));

        var response = await _client.GetAsync("/pages?page=2147483647&size=100", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Unreadable_branch_conditions_never_match()
    {
        var flow = new Flow
        {
            Id = Guid.CreateVersion7(), Name = "Bad", Method = "GET", PathTemplate = "/bad",
            Branches =
            [
                new FlowBranch { Id = Guid.CreateVersion7(), Name = "Broken", Enabled = true, Order = 0, Conditions = "{not json" },
                new FlowBranch { Id = Guid.CreateVersion7(), Name = "Catch-all", Enabled = true, IsCatchAll = true, Order = 1, Conditions = "[]" },
            ],
        };

        var compiled = FlowCache.Compile(flow);
        Assert.Equal("Catch-all", Assert.Single(compiled.Branches).Branch.Name);
    }

    [Fact]
    public async Task Templates_cannot_build_giant_strings()
    {
        await _client.CreateFlowAsync(Flow("Big", "GET", "/big", CatchAll(
            Status(),
            Body("{{ 'x' | string.pad_left 100000000 | string.size }}"))));

        var response = await _client.GetAsync("/big", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (response.IsSuccessStatusCode && long.TryParse(body, out var size))
        {
            Assert.True(size <= ScribanRenderer.MaxStringLength + 3, $"Rendered {size} characters");
        }
    }

    [Fact]
    public async Task Basic_auth_passwords_are_stored_encrypted_and_still_work()
    {
        var created = await _client.CreateFlowAsync(Flow("Basic", "GET", "/basic", CatchAll(
            Status(),
            Step("auth-check", new { mode = "basic", users = new[] { new { username = "dev", password = "s3cret" } }, onFailure = "401" }),
            Body("ok"))));

        var json = await _client.GetStringAsync($"/admin/api/flows/{created.Id}", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("s3cret", json);
        Assert.Contains(SecretProtector.Prefix, json);

        using var good = new HttpRequestMessage(HttpMethod.Get, "/basic");
        good.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("dev:s3cret")));
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(good, TestContext.Current.CancellationToken)).StatusCode);

        using var bad = new HttpRequestMessage(HttpMethod.Get, "/basic");
        bad.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("dev:wrong")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(bad, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Captured_uploads_stay_within_their_byte_limit()
    {
        var factory = _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>();
        await using var db = await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var now = DateTime.UtcNow;
        for (var i = 0; i < 5; i++)
        {
            db.CapturedUploads.Add(new CapturedUpload
            {
                Id = Guid.CreateVersion7(), CapturedAt = now.AddSeconds(i), Bucket = "b", RequestId = "r", FileName = $"f{i}",
                Size = 100, Data = new byte[100],
            });
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, await CaptureUploadProcessor.TrimAsync(db, 250, CancellationToken.None));
        var left = await db.CapturedUploads.OrderBy(u => u.CapturedAt).Select(u => u.FileName).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["f3", "f4"], left);
    }

    [Fact]
    public async Task Proxy_wire_refuses_conflicting_content_lengths()
    {
        var raw = "POST http://api.test/ HTTP/1.1\r\nHost: api.test\r\nContent-Length: 5\r\nContent-Length: 50\r\n\r\nhello";
        var head = await HttpHead.ReadAsync(new WireReader(new MemoryStream(Encoding.ASCII.GetBytes(raw))), CancellationToken.None);
        Assert.NotNull(head);
        Assert.ThrowsAny<Exception>(() => HttpBody.RequestFraming(head, out _));
    }

    [Fact]
    public async Task Proxy_wire_refuses_bare_carriage_returns()
    {
        var raw = "GET http://api.test/ HTTP/1.1\r\nHost: api.test\rX-Smuggled: 1\r\n\r\n";
        await Assert.ThrowsAnyAsync<Exception>(() =>
            HttpHead.ReadAsync(new WireReader(new MemoryStream(Encoding.ASCII.GetBytes(raw))), CancellationToken.None));
    }

    [Fact]
    public async Task Inbox_deletes_the_oldest_mail_past_its_limits()
    {
        var inbox = _factory.Services.GetRequiredService<DevEcho.Server.Mail.MailInbox>();
        for (var i = 0; i < 4; i++)
        {
            var message = new MimeKit.MimeMessage { Subject = $"m{i}", Body = new MimeKit.TextPart("plain") { Text = new string('x', 1000) } };
            message.From.Add(MimeKit.MailboxAddress.Parse("a@example.test"));
            message.To.Add(MimeKit.MailboxAddress.Parse("b@example.test"));
            await inbox.SaveAsync(message, "test", CancellationToken.None);
        }

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<DevEcho.Server.Mail.MailDbContext>>();
        var byCount = new DevEcho.Server.Mail.MailCleaner(dbFactory,
            new Options<DevEcho.Server.Mail.MailOptions>(new() { MaxStoredMessages = 3, MaxStoredBytes = 0 }), TimeProvider.System);
        Assert.Equal(1, await byCount.TrimAsync(CancellationToken.None));

        var byBytes = new DevEcho.Server.Mail.MailCleaner(dbFactory,
            new Options<DevEcho.Server.Mail.MailOptions>(new() { MaxStoredMessages = 0, MaxStoredBytes = 2500 }), TimeProvider.System);
        Assert.Equal(1, await byBytes.TrimAsync(CancellationToken.None));

        await using var db = await dbFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["m2", "m3"], await db.Messages.OrderBy(m => m.Id).Select(m => m.Subject).ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private sealed class Options<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
