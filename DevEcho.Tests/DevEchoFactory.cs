using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DevEcho.Tests;

/// <summary>Runs DevEcho in memory against its own temporary SQLite database.</summary>
public sealed class DevEchoFactory : WebApplicationFactory<Program>
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "devecho-tests", Guid.NewGuid().ToString("N"));

    public string AdminPath { get; init; } = "/admin";

    public bool RedirectRootToAdmin { get; init; }

    /// <summary>Starts the SMTP listener on <see cref="SmtpPort"/>. Off by default so test classes don't compete for ports.</summary>
    public bool SmtpEnabled { get; init; }

    /// <summary>Starts the HTTP proxy (Traffic page) on a free port. Off by default so test classes don't compete for ports.</summary>
    public bool ProxyEnabled { get; init; }

    /// <summary>More configuration, such as "DevEcho:HttpProxy:IgnoreUpstreamCertificateErrors".</summary>
    public Dictionary<string, string> ExtraSettings { get; init; } = [];

    /// <summary>A free local port for the SMTP listener.</summary>
    public int SmtpPort { get; } = FreePort();

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Folder the server serves the web UI from; holds a stand-in index.html and asset.</summary>
    public string UiPath => Path.Combine(_directory, "ui");

    /// <summary>Folder Static file processors read from.</summary>
    public string FixturesPath => Path.Combine(_directory, "fixtures");

    /// <summary>Folder holding the database (and the generated SMTP certificate).</summary>
    public string DataDirectory => _directory;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.Combine(UiPath, "assets"));
        File.WriteAllText(Path.Combine(UiPath, "index.html"),
            "<!doctype html><html><head><base href=\"/\" /><script type=\"module\" src=\"./assets/app.js\"></script></head><body></body></html>");
        File.WriteAllText(Path.Combine(UiPath, "assets", "app.js"), "console.log('ui')");

        builder.UseSetting("DevEcho:DatabasePath", Path.Combine(_directory, "devecho.db"));
        builder.UseSetting("DevEcho:AdminPath", AdminPath);
        builder.UseSetting("DevEcho:RedirectRootToAdmin", RedirectRootToAdmin.ToString());
        builder.UseSetting("DevEcho:UiPath", UiPath);
        builder.UseSetting("DevEcho:FixturesPath", FixturesPath);
        builder.UseSetting("DevEcho:Smtp:Enabled", SmtpEnabled.ToString());
        builder.UseSetting("DevEcho:Smtp:Port", SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("DevEcho:HttpProxy:Enabled", ProxyEnabled.ToString());
        builder.UseSetting("DevEcho:HttpProxy:Port", "0");
        foreach (var (key, value) in ExtraSettings)
        {
            builder.UseSetting(key, value);
        }

        // Outbound calls (Webhook, Proxy, Callback later) to http://localhost go to this in-memory server.
        builder.ConfigureServices(services =>
        {
            foreach (var name in new[] { DevEcho.Server.Calls.OutboundHttp.ClientName, DevEcho.Server.Calls.OutboundHttp.QuietClientName })
            {
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => Server.CreateHandler());
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; the temp folder is cleaned up by the OS.
        }
    }
}
