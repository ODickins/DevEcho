using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Hosting;

/// <summary>
/// Reverse proxy support (DevEcho:ForwardedHeaders): behind a proxy that terminates TLS, Request.Scheme, Request.Host
/// and the client address come from X-Forwarded-Proto, X-Forwarded-Host and X-Forwarded-For. It runs before anything
/// reads them: tracing, the admin host check, identity providers and request recording.
/// </summary>
public static class ForwardedHeadersSetup
{
    public static IServiceCollection AddDevEchoForwardedHeaders(this IServiceCollection services)
    {
        // Configured after ASP.NET Core's own setup, so ASPNETCORE_FORWARDEDHEADERS_ENABLED keeps working when ours is off.
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<DevEchoOptions>>((options, devEcho) =>
            {
                if (devEcho.Value.ForwardedHeaders.Enabled)
                {
                    Apply(options, devEcho.Value.ForwardedHeaders);
                }
            });
        return services;
    }

    public static WebApplication UseDevEchoForwardedHeaders(this WebApplication app, DevEchoOptions settings)
    {
        if (settings.ForwardedHeaders.Enabled)
        {
            app.UseForwardedHeaders();
        }

        return app;
    }

    /// <summary>Copies our settings onto ASP.NET Core's options. Throws on an address or range it can't read.</summary>
    public static void Apply(ForwardedHeadersOptions options, ForwardedHeadersSettings settings)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

        var networks = settings.KnownNetworks.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        var proxies = settings.KnownProxies.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (networks.Count == 0 && proxies.Count == 0)
        {
            // Believe any sender, like ASPNETCORE_FORWARDEDHEADERS_ENABLED. Safe only when the proxy is the way in.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            return;
        }

        // ASP.NET Core's defaults (loopback) stay; the configured proxies are added to them.
        foreach (var network in networks)
        {
            if (!System.Net.IPNetwork.TryParse(network, out var parsed))
            {
                throw new InvalidOperationException(
                    $"DevEcho:ForwardedHeaders:KnownNetworks has '{network}', which isn't an address range. Use CIDR notation such as 10.0.0.0/8.");
            }

            options.KnownIPNetworks.Add(parsed);
        }

        foreach (var proxy in proxies)
        {
            if (!IPAddress.TryParse(proxy, out var parsed))
            {
                throw new InvalidOperationException(
                    $"DevEcho:ForwardedHeaders:KnownProxies has '{proxy}', which isn't an IP address.");
            }

            options.KnownProxies.Add(parsed);
        }
    }
}
