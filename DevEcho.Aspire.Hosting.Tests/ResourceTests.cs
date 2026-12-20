using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevEcho.Aspire.Hosting.Tests;

/// <summary>What AddDevEcho and the With* methods put on the resource.</summary>
public sealed class ResourceTests
{
    private static IDistributedApplicationBuilder CreateBuilder() =>
        DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = [],
            DisableDashboard = true,
            AssemblyName = typeof(ResourceTests).Assembly.GetName().Name,
        });

    private static void Allocate(DevEchoResource resource)
    {
        var ports = new Dictionary<string, int>
        {
            [DevEchoResource.HttpEndpointName] = 5080,
            [DevEchoResource.SmtpEndpointName] = 2525,
            [DevEchoResource.ProxyEndpointName] = 8888,
        };

        foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
        {
            endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", ports[endpoint.Name]);
        }
    }

    /// <summary>
    /// The environment variables Aspire would start the resource with. Endpoints must be allocated first; consumers are
    /// executables (host network), because a container consumer waits for container-network endpoints only DCP allocates.
    /// </summary>
    private static async Task<Dictionary<string, string>> EnvironmentAsync(DistributedApplication app, IResource resource)
    {
        var configuration = await ExecutionConfigurationBuilder.Create(resource)
            .WithEnvironmentVariablesConfig()
            .BuildAsync(app.Services.GetRequiredService<DistributedApplicationExecutionContext>(), NullLogger.Instance, TestContext.Current.CancellationToken);
        Assert.Null(configuration.Exception);
        return new Dictionary<string, string>(configuration.EnvironmentVariables);
    }

    private static async Task<string?> SeedFileAsync(DevEchoResource resource, IServiceProvider services)
    {
        var callback = Assert.Single(resource.Annotations.OfType<ContainerFileSystemCallbackAnnotation>());
        Assert.Equal("/devecho-seed", callback.DestinationPath);
        var context = new ContainerFileSystemCallbackContext { Services = services, Model = resource };
        var items = (await callback.Callback(context, TestContext.Current.CancellationToken)).ToList();
        if (items.Count == 0)
        {
            return null;
        }

        var file = Assert.IsType<ContainerFile>(Assert.Single(items));
        Assert.Equal("flows.json", file.Name);
        return file.Contents;
    }

    [Fact]
    public async Task AddDevEcho_runs_the_matching_image_with_three_endpoints()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho();

        var resource = devEcho.Resource;
        Assert.Equal("devecho", resource.Name);

        var image = Assert.Single(resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("ghcr.io", image.Registry);
        Assert.Equal("odickins/devecho", image.Image);
        Assert.Equal(DevEchoContainerImageTags.Tag, image.Tag);

        var endpoints = resource.Annotations.OfType<EndpointAnnotation>().ToDictionary(e => e.Name);
        Assert.Equal(8080, endpoints["http"].TargetPort);
        Assert.Equal("http", endpoints["http"].UriScheme);
        Assert.Equal(2525, endpoints["smtp"].TargetPort);
        Assert.Equal(ProtocolType.Tcp, endpoints["smtp"].Protocol);
        Assert.Equal(8888, endpoints["proxy"].TargetPort);
        Assert.All(endpoints.Values, e => Assert.Null(e.Port));

        Assert.Contains(resource.Annotations.OfType<HealthCheckAnnotation>(), _ => true);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, resource);
        Assert.Equal("/admin", environment["DevEcho__AdminPath"]);
        Assert.Equal("devecho", environment["DevEcho__AdminHosts__0"]);
        Assert.False(environment.ContainsKey("DevEcho__SeedFile"));

        Assert.Null(await SeedFileAsync(resource, app.Services));
    }

    [Fact]
    public async Task Ports_name_and_admin_path_can_be_chosen()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho("mocks", httpPort: 5080, smtpPort: 2526, proxyPort: 8889, adminPath: "manage/");

        Assert.Equal("/manage", devEcho.Resource.AdminPath);
        var endpoints = devEcho.Resource.Annotations.OfType<EndpointAnnotation>().ToDictionary(e => e.Name);
        Assert.Equal(5080, endpoints["http"].Port);
        Assert.Equal(2526, endpoints["smtp"].Port);
        Assert.Equal(8889, endpoints["proxy"].Port);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, devEcho.Resource);
        Assert.Equal("/manage", environment["DevEcho__AdminPath"]);
        Assert.Equal("mocks", environment["DevEcho__AdminHosts__0"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void Admin_path_cannot_be_the_root(string adminPath)
    {
        var builder = CreateBuilder();
        Assert.Throws<ArgumentException>(() => builder.AddDevEcho(adminPath: adminPath));
    }

    [Fact]
    public async Task Endpoint_expressions_give_urls_hosts_and_ports()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho();
        Allocate(devEcho.Resource);
        var resource = devEcho.Resource;
        var token = TestContext.Current.CancellationToken;

        Assert.Equal("http://localhost:5080", await resource.BaseUrl.GetValueAsync(token));
        Assert.Equal("http://localhost:5080/admin", await resource.AdminUrl.GetValueAsync(token));
        Assert.Equal("http://localhost:5080/admin/api", await resource.AdminApiUrl.GetValueAsync(token));
        Assert.Equal("http://localhost:5080/v3/mail/send", await resource.UrlFor("v3/mail/send").GetValueAsync(token));
        Assert.Equal("http://localhost:8888", await resource.ProxyUrl.GetValueAsync(token));
        Assert.Equal("localhost", await resource.SmtpHost.GetValueAsync(token));
        Assert.Equal("2525", await resource.SmtpPort.GetValueAsync(token));
        Assert.Equal("smtp://localhost:2525", await resource.SmtpUrl.GetValueAsync(token));
    }

    [Fact]
    public async Task Consumer_helpers_set_proxy_smtp_and_url_variables()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho();
        Allocate(devEcho.Resource);

        var shop = builder.AddExecutable("shop", "shop", ".")
            .WithDevEchoUrl(devEcho, "Stripe__BaseUrl")
            .WithDevEchoUrl(devEcho, "Sms__Endpoint", "/sms/json")
            .WithDevEchoSmtp(devEcho)
            .WithDevEchoSmtp(devEcho, "Mail__Server", "Mail__ServerPort")
            .WithDevEchoProxy(devEcho);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, shop.Resource);
        Assert.Equal("http://localhost:5080", environment["Stripe__BaseUrl"]);
        Assert.Equal("http://localhost:5080/sms/json", environment["Sms__Endpoint"]);
        Assert.Equal("localhost", environment["Smtp__Host"]);
        Assert.Equal("2525", environment["Smtp__Port"]);
        Assert.Equal("localhost", environment["Mail__Server"]);
        Assert.Equal("2525", environment["Mail__ServerPort"]);
        Assert.Equal("http://localhost:8888", environment["HTTP_PROXY"]);
        Assert.Equal("http://localhost:8888", environment["HTTPS_PROXY"]);
        Assert.Equal("http://localhost:8888", environment["https_proxy"]);
        Assert.Equal("localhost,127.0.0.1,::1", environment["NO_PROXY"]);

        Assert.Contains(shop.Resource.Annotations.OfType<ResourceRelationshipAnnotation>(), r => r.Resource == devEcho.Resource);
    }

    [Fact]
    public async Task Proxy_without_bypass_list_sets_no_NO_PROXY()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho();
        Allocate(devEcho.Resource);
        var shop = builder.AddExecutable("shop", "shop", ".").WithDevEchoProxy(devEcho, noProxy: "");

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, shop.Resource);
        Assert.False(environment.ContainsKey("NO_PROXY"));
        Assert.True(environment.ContainsKey("HTTP_PROXY"));
    }

    [Fact]
    public async Task Templates_and_flows_merge_into_one_seed_file()
    {
        var builder = CreateBuilder();
        var file = Path.Combine(Path.GetTempPath(), $"devecho-aspire-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, """
            [
              { "name": "Mine", "method": "GET", "pathTemplate": "/mine", "branches": [] },
              // Overrides the SendGrid template, which comes earlier.
              { "name": "My SendGrid", "method": "post", "pathTemplate": "/v3/mail/send", "branches": [] },
            ]
            """, TestContext.Current.CancellationToken);

        try
        {
            var devEcho = builder.AddDevEcho()
                .WithTemplates(DevEchoTemplates.Email.SendGrid, DevEchoTemplates.Sms.Twilio)
                .WithTemplates("payments/stripe/create-payment-intent")
                .WithFlows(file)
                .WithFlowsJson("""{ "name": "Inline", "method": "DELETE", "pathTemplate": "/inline", "branches": [] }""");

            using var app = builder.Build();
            var environment = await EnvironmentAsync(app, devEcho.Resource);
            Assert.Equal("/devecho-seed/flows.json", environment["DevEcho__SeedFile"]);
            Assert.Equal("replace", environment["DevEcho__SeedMode"]);

            var seed = JsonNode.Parse((await SeedFileAsync(devEcho.Resource, app.Services))!)!.AsArray();
            Assert.Equal(
                ["My SendGrid", DevEchoTemplates.Sms.Twilio.Name, DevEchoTemplates.Payments.Stripe.CreatePaymentIntent.Name, "Mine", "Inline"],
                seed.Select(flow => flow!["name"]!.GetValue<string>()).ToArray());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Seed_mode_add_is_passed_on()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho().WithTemplates(DevEchoTemplates.Email.All).WithSeedMode(DevEchoSeedMode.Add);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, devEcho.Resource);
        Assert.Equal("add", environment["DevEcho__SeedMode"]);
    }

    [Fact]
    public void Unknown_template_id_throws()
    {
        var builder = CreateBuilder();
        var error = Assert.Throws<ArgumentException>(() => builder.AddDevEcho().WithTemplates("email/nope"));
        Assert.Contains("email/nope", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_or_broken_flow_files_fail_with_a_clear_message()
    {
        var builder = CreateBuilder();
        var missing = builder.AddDevEcho("missing").WithFlows("does-not-exist.json");
        var broken = builder.AddDevEcho("broken").WithFlowsJson("[ { \"name\": ");
        var notFlows = builder.AddDevEcho("not-flows").WithFlowsJson("[ 1, 2 ]");
        using var app = builder.Build();

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => SeedFileAsync(missing.Resource, app.Services));
        Assert.Contains("does-not-exist.json", error.Message, StringComparison.Ordinal);
        error = await Assert.ThrowsAsync<DistributedApplicationException>(() => SeedFileAsync(broken.Resource, app.Services));
        Assert.Contains("aren't valid JSON", error.Message, StringComparison.Ordinal);
        error = await Assert.ThrowsAsync<DistributedApplicationException>(() => SeedFileAsync(notFlows.Resource, app.Services));
        Assert.Contains("array of flow objects", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithFlows_resolves_paths_against_the_AppHost_folder()
    {
        var builder = CreateBuilder();
        builder.AddDevEcho().WithFlows("mocks/flows.json");
        var source = Assert.Single(builder.Resources.OfType<DevEchoResource>().Single().Annotations.OfType<DevEchoSeedAnnotation>().Single().Sources);
        Assert.Equal(Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "mocks", "flows.json")), source.Description);
    }

    [Fact]
    public async Task Data_volume_fixtures_and_settings()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho()
            .WithDataVolume()
            .WithFixtures("fixtures", isReadOnly: true)
            .WithSetting("HistoryRetention", "1.00:00:00")
            .WithSetting("Smtp:MaxMessageSize", "1000")
            .WithSetting("DevEcho__DiagnosticHeaders", "false");

        var mounts = devEcho.Resource.Annotations.OfType<ContainerMountAnnotation>().ToList();
        Assert.Contains(mounts, m => m.Target == "/data" && m.Type == ContainerMountType.Volume && m.Source!.Contains("data", StringComparison.Ordinal));
        Assert.Contains(mounts, m => m.Target == "/fixtures" && m.IsReadOnly);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, devEcho.Resource);
        Assert.Equal("/fixtures", environment["DevEcho__FixturesPath"]);
        Assert.Equal("1.00:00:00", environment["DevEcho__HistoryRetention"]);
        Assert.Equal("1000", environment["DevEcho__Smtp__MaxMessageSize"]);
        Assert.Equal("false", environment["DevEcho__DiagnosticHeaders"]);
    }

    [Fact]
    public async Task Reference_gives_service_discovery_variables()
    {
        var builder = CreateBuilder();
        var devEcho = builder.AddDevEcho();
        Allocate(devEcho.Resource);
        var shop = builder.AddExecutable("shop", "shop", ".").WithReference(devEcho);

        using var app = builder.Build();
        var environment = await EnvironmentAsync(app, shop.Resource);
        Assert.Equal("http://localhost:5080", environment["services__devecho__http__0"]);
        Assert.Contains(environment.Keys, k => k.StartsWith("services__devecho__smtp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Empty_flow_list_still_makes_an_array()
    {
        var json = await DevEchoSeedFile.BuildAsync([DevEchoSeedSource.FromJson("[]")], TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Array, JsonDocument.Parse(json).RootElement.ValueKind);
    }
}
