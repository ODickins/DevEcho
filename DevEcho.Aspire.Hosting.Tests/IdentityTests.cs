using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using DevEcho.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevEcho.Aspire.Hosting.Tests;

/// <summary>Mock identity providers set up from the AppHost, and the helpers that point apps at them.</summary>
public sealed class IdentityTests
{
    private static IDistributedApplicationBuilder CreateBuilder() =>
        DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = [],
            DisableDashboard = true,
            AssemblyName = typeof(IdentityTests).Assembly.GetName().Name,
        });

    private static void Allocate(IResource resource, int port)
    {
        foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
        {
            endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", endpoint.Name switch
            {
                DevEchoResource.SmtpEndpointName => 2525,
                DevEchoResource.ProxyEndpointName => 8888,
                _ => port,
            });
        }
    }

    private static async Task<Dictionary<string, string>> EnvironmentAsync(DistributedApplication app, IResource resource)
    {
        var configuration = await ExecutionConfigurationBuilder.Create(resource)
            .WithEnvironmentVariablesConfig()
            .BuildAsync(app.Services.GetRequiredService<DistributedApplicationExecutionContext>(), NullLogger.Instance, TestContext.Current.CancellationToken);
        Assert.Null(configuration.Exception);
        return new Dictionary<string, string>(configuration.EnvironmentVariables);
    }

    private static async Task<JsonArray?> IdentityFileAsync(DevEchoResource resource, IServiceProvider services)
    {
        var callback = Assert.Single(resource.Annotations.OfType<ContainerFileSystemCallbackAnnotation>());
        var context = new ContainerFileSystemCallbackContext { Services = services, Model = resource };
        var file = (await callback.Callback(context, TestContext.Current.CancellationToken)).OfType<ContainerFile>().SingleOrDefault(f => f.Name == "identity.json");
        return file is null ? null : JsonNode.Parse(file.Contents!)!.AsArray();
    }

    private static (IDistributedApplicationBuilder Builder, IResourceBuilder<DevEchoResource> DevEcho, IResourceBuilder<ExecutableResource> Web) EntraSetup()
    {
        var builder = CreateBuilder();
        var web = builder.AddExecutable("web", "dotnet", ".").WithHttpsEndpoint(name: "https");
        var devEcho = builder.AddDevEcho()
            .WithIdentityProvider(DevEchoIdentityTemplate.EntraId, entra => entra
                .WithUser("alex@contoso.onmicrosoft.com", "Alex Admin", u => u.InGroups("App Admins").WithRoles("Admin"))
                .WithUser("sam.developer@contoso.onmicrosoft.com", configure: u => u.InGroups("Developers").WithClaim("employee_id", "42"))
                .WithApp("web", app => app.WithRedirectUri(web).WithClientSecret("dev-only-secret"))
                .WithApp("api", app => app.WithScopes("access_as_user")));
        return (builder, devEcho, web);
    }

    [Fact]
    public async Task Identity_providers_go_in_a_seed_file_with_fixed_ids_and_the_browser_address()
    {
        var (builder, devEcho, web) = EntraSetup();
        Allocate(devEcho.Resource, 5080);
        Allocate(web.Resource, 7001);
        using var app = builder.Build();

        var environment = await EnvironmentAsync(app, devEcho.Resource);
        Assert.Equal("/devecho-seed/identity.json", environment["DevEcho__IdentitySeedFile"]);
        Assert.Equal("replace", environment["DevEcho__SeedMode"]);
        Assert.False(environment.ContainsKey("DevEcho__SeedFile"));

        var providers = await IdentityFileAsync(devEcho.Resource, app.Services);
        var entra = Assert.Single(providers!)!;
        Assert.Equal("entra", (string?)entra["slug"]);
        Assert.Equal("entra-id", (string?)entra["template"]);
        Assert.False((bool)entra["sampleUsers"]!);
        var settings = entra["config"]!["settings"]!;
        Assert.True(Guid.TryParse((string?)settings["tenant"], out _));
        Assert.Equal("http://localhost:5080", (string?)settings["publicBaseUrl"]);
        Assert.Equal("ids", (string?)settings["groupClaim"]);

        var groups = entra["config"]!["groups"]!.AsArray().Select(g => (string?)g!["name"]).ToList();
        Assert.Equal(["App Admins", "Developers"], groups);
        var sam = entra["config"]!["users"]![1]!;
        Assert.Equal("Sam Developer", (string?)sam["displayName"]);
        Assert.Equal("sam.developer@contoso.onmicrosoft.com", (string?)sam["email"]);

        var apps = entra["config"]!["apps"]!.AsArray();
        Assert.Equal("https://localhost:7001/signin-oidc", (string?)apps[0]!["redirectUris"]![0]);
        Assert.Equal("dev-only-secret", (string?)apps[0]!["clientSecret"]);
        var apiId = (string?)apps[1]!["clientId"];
        Assert.True(Guid.TryParse(apiId, out _));
        Assert.Equal($"api://{apiId}", (string?)apps[1]!["identifierUri"]);

        // A second AppHost run makes the same ids, so tokens and app settings survive restarts.
        var (again, devEchoAgain, webAgain) = EntraSetup();
        Allocate(devEchoAgain.Resource, 5080);
        Allocate(webAgain.Resource, 7001);
        using var appAgain = again.Build();
        var second = (await IdentityFileAsync(devEchoAgain.Resource, appAgain.Services))![0]!;
        Assert.Equal((string?)settings["tenant"], (string?)second["config"]!["settings"]!["tenant"]);
        Assert.Equal(apiId, (string?)second["config"]!["apps"]![1]!["clientId"]);
    }

    [Fact]
    public async Task Entra_helper_fills_the_AzureAd_section()
    {
        var (builder, devEcho, web) = EntraSetup();
        web.WithDevEchoEntraId(devEcho, app: "web");
        var api = builder.AddExecutable("api", "dotnet", ".").WithDevEchoEntraId(devEcho, app: "api");
        Allocate(devEcho.Resource, 5080);
        Allocate(web.Resource, 7001);
        using var app = builder.Build();

        var providers = await IdentityFileAsync(devEcho.Resource, app.Services);
        var tenant = (string?)providers![0]!["config"]!["settings"]!["tenant"];
        var webEnvironment = await EnvironmentAsync(app, web.Resource);
        Assert.Equal("http://localhost:5080/admin/idp/entra/", webEnvironment["AzureAd__Instance"]);
        Assert.Equal(tenant, webEnvironment["AzureAd__TenantId"]);
        Assert.Equal("contoso.onmicrosoft.com", webEnvironment["AzureAd__Domain"]);
        Assert.Equal((string?)providers[0]!["config"]!["apps"]![0]!["clientId"], webEnvironment["AzureAd__ClientId"]);
        Assert.Equal("dev-only-secret", webEnvironment["AzureAd__ClientSecret"]);
        Assert.Equal("false", webEnvironment["AzureAd__RequireHttpsMetadata"]);
        Assert.False(webEnvironment.ContainsKey("AzureAd__Audience"));
        Assert.Equal($"http://localhost:5080/admin/idp/entra/{tenant}/v2.0", webEnvironment["AzureAd__TokenValidationParameters__ValidIssuers__0"]);
        Assert.Equal($"http://localhost:5080/admin/idp/entra/{tenant}/", webEnvironment["AzureAd__TokenValidationParameters__ValidIssuers__1"]);

        var apiEnvironment = await EnvironmentAsync(app, api.Resource);
        Assert.Equal((string?)providers[0]!["config"]!["apps"]![1]!["clientId"], apiEnvironment["AzureAd__ClientId"]);
        Assert.False(apiEnvironment.ContainsKey("AzureAd__Audience"));
        Assert.False(apiEnvironment.ContainsKey("AzureAd__ClientSecret"));
    }

    [Fact]
    public async Task Generic_helper_gives_authority_and_metadata_for_each_template()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho()
            .WithIdentityProvider(DevEchoIdentityTemplate.Keycloak, k => k.WithApp("Web App"))
            .WithIdentityProvider(DevEchoIdentityTemplate.Auth0, a => a.WithApp("spa"))
            .WithIdentityProvider(DevEchoIdentityTemplate.GenericSaml, s => s.WithApp("portal", app => app.WithSaml("urn:portal")));
        var keycloak = builder.AddExecutable("k", "dotnet", ".").WithDevEchoIdentity(devEcho, "keycloak", "Web App");
        var auth0 = builder.AddExecutable("a", "dotnet", ".").WithDevEchoIdentity(devEcho, "auth0", "spa", section: "Auth0");
        var saml = builder.AddExecutable("s", "dotnet", ".").WithDevEchoIdentity(devEcho, "saml", "portal", section: "Saml2");
        Allocate(devEcho.Resource, 5080);
        using var app = builder.Build();

        var k = await EnvironmentAsync(app, keycloak.Resource);
        Assert.Equal("http://localhost:5080/admin/idp/keycloak/realms/dev", k["Authentication__Authority"]);
        Assert.Equal("http://localhost:5080/admin/idp/keycloak/realms/dev/.well-known/openid-configuration", k["Authentication__MetadataAddress"]);
        Assert.Equal("web-app", k["Authentication__ClientId"]);

        var a = await EnvironmentAsync(app, auth0.Resource);
        Assert.Equal("http://localhost:5080/admin/idp/auth0/", a["Auth0__Authority"]);
        Assert.Equal(24, a["Auth0__ClientId"].Length);

        var s = await EnvironmentAsync(app, saml.Resource);
        Assert.Equal("http://localhost:5080/admin/idp/saml/saml/metadata", s["Saml2__MetadataAddress"]);
        Assert.Equal("urn:portal", s["Saml2__EntityId"]);
    }

    [Fact]
    public async Task Unknown_providers_and_apps_fail_with_a_clear_message()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho().WithIdentityProvider(DevEchoIdentityTemplate.Okta);
        Assert.Throws<ArgumentException>(() => devEcho.WithIdentityProvider(DevEchoIdentityTemplate.Okta));
        Assert.Throws<ArgumentException>(() => devEcho.WithIdentityProvider(DevEchoIdentityTemplate.Okta, slug: "Not OK"));
        var consumer = builder.AddExecutable("c", "dotnet", ".").WithDevEchoIdentity(devEcho, "okta", "missing");
        var entraConsumer = builder.AddExecutable("e", "dotnet", ".").WithDevEchoEntraId(devEcho, app: "web", provider: "okta");
        Allocate(devEcho.Resource, 5080);
        using var app = builder.Build();

        foreach (var resource in new IResource[] { consumer.Resource, entraConsumer.Resource })
        {
            var problem = await Assert.ThrowsAsync<DistributedApplicationException>(() => ExecutionConfigurationBuilder.Create(resource)
                .WithEnvironmentVariablesConfig()
                .BuildAsync(app.Services.GetRequiredService<DistributedApplicationExecutionContext>(), NullLogger.Instance, TestContext.Current.CancellationToken));
            Assert.Contains("okta", problem.Message, StringComparison.Ordinal);
        }

        // With no people of its own, a provider gets the template's sample people.
        var okta = (await IdentityFileAsync(devEcho.Resource, app.Services))![0]!;
        Assert.True((bool)okta["sampleUsers"]!);
        Assert.Equal("default", (string?)okta["config"]!["settings"]!["tenant"]);
    }

    [Fact]
    public async Task The_server_loads_the_seed_and_signs_in_with_the_AppHost_values()
    {
        var token = TestContext.Current.CancellationToken;
        var (builder, devEcho, web) = EntraSetup();
        devEcho.WithIdentityProvider(DevEchoIdentityTemplate.Keycloak, k => k.WithSampleUsers().WithUser("pat@example.com", configure: u => u.InGroups("Developers")));
        Allocate(devEcho.Resource, 5080);
        Allocate(web.Resource, 7001);
        using var app = builder.Build();
        var seed = (await IdentityFileAsync(devEcho.Resource, app.Services))!;
        var tenant = (string?)seed[0]!["config"]!["settings"]!["tenant"];
        var apiId = (string?)seed[0]!["config"]!["apps"]![1]!["clientId"];

        var file = Path.Combine(Path.GetTempPath(), $"devecho-aspire-identity-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, seed.ToJsonString(), token);
        try
        {
            async Task<(JsonObject Entra, JsonObject Keycloak)> LoadAsync()
            {
                using var factory = new DevEchoFactory { ExtraSettings = { ["DevEcho:IdentitySeedFile"] = file, ["DevEcho:SeedMode"] = "replace" } };
                using var client = factory.CreateClient();
                var startup = await client.GetFromJsonAsync<JsonObject>("/admin/health/startup", token);
                Assert.Equal("Healthy", (string?)startup!["status"]);

                var list = await client.GetFromJsonAsync<JsonArray>("/admin/api/identity/providers", token);
                var entraId = list!.Single(p => (string?)p!["slug"] == "entra")!["id"];
                var keycloakId = list!.Single(p => (string?)p!["slug"] == "keycloak")!["id"];

                // The issuer is the browser's address from the AppHost, whichever host the app calls.
                var discovery = await client.GetFromJsonAsync<JsonObject>($"/admin/idp/entra/{tenant}/v2.0/.well-known/openid-configuration", token);
                Assert.Equal($"http://localhost:5080/admin/idp/entra/{tenant}/v2.0", (string?)discovery!["issuer"]);

                using var tokens = await client.PostAsync($"/admin/idp/entra/{tenant}/oauth2/v2.0/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "password", ["client_id"] = apiId!, ["username"] = "alex@contoso.onmicrosoft.com", ["scope"] = $"api://{apiId}/access_as_user",
                }), token);
                Assert.True(tokens.IsSuccessStatusCode, await tokens.Content.ReadAsStringAsync(token));

                return (
                    (await client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/providers/{entraId}", token))!,
                    (await client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/providers/{keycloakId}", token))!);
            }

            var first = await LoadAsync();
            var users = first.Entra["config"]!["users"]!.AsArray();
            Assert.Equal(2, users.Count);
            Assert.Single(users[0]!["groups"]!.AsArray());
            var keycloakUsers = first.Keycloak["config"]!["users"]!.AsArray().Select(u => (string?)u!["username"]).ToList();
            Assert.Contains("pat@example.com", keycloakUsers);
            Assert.Equal(5, keycloakUsers.Count);

            // Loaded again into a fresh database, people keep their object ids.
            var second = await LoadAsync();
            Assert.Equal(
                first.Entra["config"]!["users"]!.AsArray().Select(u => (string?)u!["id"]),
                second.Entra["config"]!["users"]!.AsArray().Select(u => (string?)u!["id"]));
            Assert.Equal(
                first.Keycloak["config"]!["groups"]!.AsArray().Select(g => (string?)g!["id"]),
                second.Keycloak["config"]!["groups"]!.AsArray().Select(g => (string?)g!["id"]));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
