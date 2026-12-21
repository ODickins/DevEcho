using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>DevEcho:ForwardedHeaders: running behind a reverse proxy that terminates TLS.</summary>
public sealed class ForwardedHeadersTests : IDisposable
{
    private const string ProxyHost = "devecho.example";
    private const string TestRemoteIpHeader = "x-test-remote-ip";
    private readonly List<IDisposable> _owned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var item in Enumerable.Reverse(_owned))
        {
            item.Dispose();
        }
    }

    /// <summary>
    /// A DevEcho whose connections come from the address in the x-test-remote-ip header (TestServer has none),
    /// set before DevEcho's own pipeline runs, as a real connection's address would be.
    /// </summary>
    private HttpClient Start(bool enabled, params (string Key, string Value)[] settings)
    {
        var extra = new Dictionary<string, string>
        {
            ["DevEcho:ForwardedHeaders:Enabled"] = enabled.ToString(),
            ["DevEcho:AdminHosts:0"] = ProxyHost,
        };
        foreach (var (key, value) in settings)
        {
            extra[key] = value;
        }

        var factory = new DevEchoFactory { ExtraSettings = extra };
        _owned.Add(factory);
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddTransient<IStartupFilter, RemoteIpFromHeader>()));
        _owned.Add(app);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost") });
        _owned.Add(client);
        return client;
    }

    private sealed class RemoteIpFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(TestRemoteIpHeader, out var ip))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static HttpRequestMessage ThroughProxy(HttpMethod method, string path, string? from = null, string forwardedHost = ProxyHost)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", forwardedHost);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        if (from is not null)
        {
            request.Headers.Add(TestRemoteIpHeader, from);
        }

        return request;
    }

    private static async Task<JsonObject> CreateProviderAsync(HttpClient client, string template)
    {
        var response = await client.PostAsJsonAsync("/admin/api/identity/providers", new { template }, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    private static async Task<JsonObject> DiscoveryAsync(HttpClient client, string? from = null)
    {
        using var request = ThroughProxy(HttpMethod.Get, "/admin/idp/oidc/.well-known/openid-configuration", from);
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
    }

    [Fact]
    public async Task Identity_discovery_uses_the_forwarded_scheme_and_host_when_on()
    {
        var client = Start(enabled: true);
        await CreateProviderAsync(client, "generic-oidc");

        var doc = await DiscoveryAsync(client);
        const string expected = $"https://{ProxyHost}/admin/idp/oidc";
        Assert.Equal(expected, (string?)doc["issuer"]);
        Assert.Equal(expected + "/token", (string?)doc["token_endpoint"]);
        Assert.StartsWith(expected + "/", (string?)doc["jwks_uri"]);
        Assert.StartsWith(expected + "/", (string?)doc["userinfo_endpoint"]);
        Assert.StartsWith(expected + "/", (string?)doc["authorization_endpoint"]);
    }

    [Fact]
    public async Task Entra_discovery_uses_the_forwarded_scheme_and_host_when_on()
    {
        var client = Start(enabled: true);
        var provider = await CreateProviderAsync(client, "entra-id");
        var tenant = (string)provider["tenant"]!;

        using var request = ThroughProxy(HttpMethod.Get, $"/admin/idp/entra/{tenant}/v2.0/.well-known/openid-configuration");
        var doc = (await (await client.SendAsync(request, Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal($"https://{ProxyHost}/admin/idp/entra/{tenant}/oauth2/v2.0/token", (string?)doc["token_endpoint"]);
        Assert.StartsWith($"https://{ProxyHost}/admin/idp/entra/", (string?)doc["jwks_uri"]);
        Assert.StartsWith($"https://{ProxyHost}/admin/idp/entra/", (string?)doc["issuer"]);
    }

    [Fact]
    public async Task Saml_try_sign_in_sends_the_response_to_the_forwarded_address_when_on()
    {
        var client = Start(enabled: true);
        var provider = await CreateProviderAsync(client, "generic-saml");

        using var start = ThroughProxy(HttpMethod.Post, $"/admin/api/identity/providers/{provider["id"]}/try/saml");
        start.Content = JsonContent.Create(new { clientId = (string?)null });
        var started = await client.SendAsync(start, Ct);
        Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync(Ct));
        var next = (string)(await started.Content.ReadFromJsonAsync<JsonObject>(Ct))!["url"]!;
        var requestId = next[(next.LastIndexOf('/') + 1)..];

        var page = (await client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/sign-in/{requestId}", Ct))!;
        Assert.Equal($"https://{ProxyHost}/admin/api/identity/providers/{provider["id"]}/try/saml/acs", (string?)page["returnTo"]);
    }

    [Fact]
    public async Task Forwarded_headers_are_ignored_when_off()
    {
        var client = Start(enabled: false);
        await CreateProviderAsync(client, "generic-oidc");

        var doc = await DiscoveryAsync(client);
        Assert.Equal("http://localhost/admin/idp/oidc", (string?)doc["issuer"]);
        Assert.Equal("http://localhost/admin/idp/oidc/token", (string?)doc["token_endpoint"]);
    }

    [Fact]
    public async Task Known_networks_limit_whose_headers_we_believe()
    {
        var client = Start(enabled: true, ("DevEcho:ForwardedHeaders:KnownNetworks:0", "10.0.0.0/8"));
        await CreateProviderAsync(client, "generic-oidc");

        Assert.Equal("http://localhost/admin/idp/oidc", (string?)(await DiscoveryAsync(client, from: "192.168.1.5"))["issuer"]);
        Assert.Equal($"https://{ProxyHost}/admin/idp/oidc", (string?)(await DiscoveryAsync(client, from: "10.1.2.3"))["issuer"]);
    }

    [Fact]
    public async Task Known_proxies_limit_whose_headers_we_believe()
    {
        var client = Start(enabled: true, ("DevEcho:ForwardedHeaders:KnownProxies:0", "10.1.2.3"));
        await CreateProviderAsync(client, "generic-oidc");

        Assert.Equal("http://localhost/admin/idp/oidc", (string?)(await DiscoveryAsync(client, from: "10.1.2.4"))["issuer"]);
        Assert.Equal($"https://{ProxyHost}/admin/idp/oidc", (string?)(await DiscoveryAsync(client, from: "10.1.2.3"))["issuer"]);
    }

    [Fact]
    public async Task Admin_host_check_applies_to_the_forwarded_host()
    {
        var client = Start(enabled: true);

        using var unknown = ThroughProxy(HttpMethod.Get, "/admin/api/identity/providers", forwardedHost: "rebind.attacker.test");
        var refused = await client.SendAsync(unknown, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("rebind.attacker.test", await refused.Content.ReadAsStringAsync(Ct));

        using var known = ThroughProxy(HttpMethod.Get, "/admin/api/identity/providers");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(known, Ct)).StatusCode);
    }

    [Fact]
    public async Task Admin_changes_from_the_forwarded_origin_are_same_site()
    {
        var client = Start(enabled: true);

        using var request = ThroughProxy(HttpMethod.Post, "/admin/api/identity/providers");
        request.Headers.Add("Origin", $"https://{ProxyHost}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Content = JsonContent.Create(new { template = "generic-oidc" });
        var response = await client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private static object OAuthFlow() => Flow("Sign-in", "ANY", "/oauth/{**endpoint}", CatchAll(Status(),
        Step("oauth-server", new { issuerPath = "/oauth", issuerUrl = "", subject = "user-1", scopes = "openid" })));

    [Fact]
    public async Task OAuth_server_issuer_follows_the_forwarded_address_when_on()
    {
        var client = Start(enabled: true);
        await client.CreateFlowAsync(OAuthFlow());

        using var request = ThroughProxy(HttpMethod.Get, "/oauth/.well-known/openid-configuration");
        var doc = (await (await client.SendAsync(request, Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal($"https://{ProxyHost}/oauth", (string?)doc["issuer"]);
        Assert.Equal($"https://{ProxyHost}/oauth/token", (string?)doc["token_endpoint"]);
    }

    [Fact]
    public async Task OAuth_server_ignores_forwarded_headers_when_off()
    {
        var client = Start(enabled: false);
        await client.CreateFlowAsync(OAuthFlow());

        using var request = ThroughProxy(HttpMethod.Get, "/oauth/.well-known/openid-configuration");
        request.Headers.Host = "devecho:8080";
        var doc = (await (await client.SendAsync(request, Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("http://devecho:8080/oauth", (string?)doc["issuer"]);
    }

    [Fact]
    public async Task Mocks_see_the_forwarded_client_address_when_on()
    {
        var client = Start(enabled: true);
        await client.CreateFlowAsync(Flow("Who", "GET", "/who", CatchAll(Status(), Body("{{ request.remote_ip }}"))));

        using var request = ThroughProxy(HttpMethod.Get, "/who");
        Assert.Equal("203.0.113.7", await (await client.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public void Bad_addresses_are_reported_by_setting_name()
    {
        var options = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions();
        var error = Assert.Throws<InvalidOperationException>(() => DevEcho.Server.Hosting.ForwardedHeadersSetup.Apply(options,
            new DevEcho.Server.ForwardedHeadersSettings { Enabled = true, KnownNetworks = ["10.0.0.0/33"] }));
        Assert.Contains("KnownNetworks", error.Message);
    }
}
