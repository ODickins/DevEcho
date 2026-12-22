namespace DevEcho.Server;

/// <summary>
/// Settings bound from the "DevEcho" configuration section.
/// In Docker, set them with environment variables such as <c>DevEcho__AdminPath=/admin</c>.
/// </summary>
public sealed class DevEchoOptions
{
    public const string SectionName = "DevEcho";

    /// <summary>
    /// Path the management UI is served under; its API is at {AdminPath}/api. Everything DevEcho serves for itself
    /// lives below this path, and requests below it never reach flows.
    /// </summary>
    public string AdminPath { get; set; } = "/admin";

    /// <summary>
    /// Redirects requests for "/" to the admin UI. While it is on, "/" is reserved and no flow can use it.
    /// </summary>
    public bool RedirectRootToAdmin { get; set; } = true;

    /// <summary>Folder Static file processors serve fixtures from. Relative paths are resolved against the content root.</summary>
    public string FixturesPath { get; set; } = "fixtures";

    /// <summary>Folder holding the built web UI (index.html and assets). Relative paths are resolved against the content root.</summary>
    public string UiPath { get; set; } = "wwwroot";

    /// <summary>SQLite database file. Relative paths are resolved against the content root.</summary>
    public string DatabasePath { get; set; } = "data/devecho.db";

    /// <summary>How long flow history is kept. Zero or negative keeps history forever.</summary>
    public TimeSpan HistoryRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often the background worker deletes expired history.</summary>
    public TimeSpan HistoryCleanupInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Request and response bodies larger than this (in bytes) are truncated in history.</summary>
    public int MaxCapturedBodyLength { get; set; } = 1024 * 1024;

    /// <summary>
    /// Most bytes Capture upload steps keep in total. Past it, the oldest captured files are deleted as new ones arrive.
    /// Zero or negative: no limit (they're still deleted with history).
    /// </summary>
    public long MaxCapturedUploadBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>
    /// How many earlier versions of each flow are kept. Zero or negative keeps none, and removes the ones there are at startup.
    /// </summary>
    public int MaxFlowVersions { get; set; } = 50;

    /// <summary>
    /// Most bytes the earlier versions of one flow take up together. Past it the oldest go first; the latest one always stays.
    /// Zero or negative: no limit.
    /// </summary>
    public long MaxFlowVersionBytes { get; set; } = 20L * 1024 * 1024;

    /// <summary>Adds X-DevEcho-* headers to mock responses (matched flow, errors).</summary>
    public bool DiagnosticHeaders { get; set; } = true;

    /// <summary>
    /// Origins allowed to call the admin API from a browser (CORS), e.g. "http://localhost:5173".
    /// Use "*" to allow any origin. Empty disables CORS (the web UI's own proxy needs none).
    /// </summary>
    public string[] CorsOrigins { get; set; } = [];

    /// <summary>
    /// Extra host names the admin UI and API answer to, besides localhost, IP addresses, this machine's name and the
    /// SMTP/proxy public host names. Use it when you open the UI by another name (an ingress, "devecho.local").
    /// "*.example.test" allows sub-domains; "*" turns the check off. Mocks answer any host name regardless.
    /// </summary>
    public string[] AdminHosts { get; set; } = [];

    /// <summary>
    /// Mock responses that a browser could run as a page (HTML, SVG, XML) get "Content-Security-Policy: sandbox ..."
    /// unless the flow sets its own policy. Scripts and forms still work, but the page can't act as the admin UI,
    /// which shares this origin. Turn off only if a mocked page needs cookies or storage on this origin.
    /// </summary>
    public bool SandboxMockPages { get; set; } = true;

    /// <summary>
    /// Address ranges DevEcho never connects to from Webhook, Callback later, Proxy steps, the debugging proxy, replay
    /// or the test email button. The defaults are link-local and cloud metadata addresses (AWS, Azure, GCP, Alibaba).
    /// </summary>
    public string[] BlockedOutboundNetworks { get; set; } =
        ["169.254.0.0/16", "fe80::/10", "fd00:ec2::254/128", "100.100.100.200/32"];

    /// <summary>
    /// A JSON file holding an array of flows (the same format Export produces), added at startup.
    /// Empty seeds nothing. Relative paths are resolved against the content root.
    /// </summary>
    public string? SeedFile { get; set; }

    /// <summary>
    /// How the seed file treats a flow that already exists with the same method and path:
    /// "add" (default) leaves it alone, so changes made in the UI survive restarts;
    /// "replace" overwrites it with the file's version on every start.
    /// </summary>
    public string SeedMode { get; set; } = "add";

    /// <summary>
    /// A JSON file holding an array of identity providers (the Identity page's export format), added at startup.
    /// <see cref="SeedMode"/> applies, matching providers by their address name (slug).
    /// </summary>
    public string? IdentitySeedFile { get; set; }

    /// <summary>
    /// Folder of ready-made flow templates (one flow per JSON file, grouped in folders), offered by "New from template"
    /// on the Flows page. The image ships them in /app/seeds. Relative paths are resolved against the content root,
    /// then the app's own folder.
    /// </summary>
    public string TemplatesPath { get; set; } = "seeds";

    /// <summary>
    /// Reading X-Forwarded-Proto, X-Forwarded-Host and X-Forwarded-For from a reverse proxy that terminates TLS
    /// (an ingress, a Gateway, Traefik, nginx). Off by default.
    /// </summary>
    public ForwardedHeadersSettings ForwardedHeaders { get; set; } = new();

    public string NormalizedAdminPath => NormalizeAdminPath(AdminPath);

    public static string NormalizeAdminPath(string? path)
    {
        var trimmed = (path ?? string.Empty).Trim().Trim('/');
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("DevEcho:AdminPath must not be empty or '/', because the root path is used for mocks.");
        }

        return "/" + trimmed;
    }

    public string ResolveDatabasePath(string contentRoot) => Path.GetFullPath(DatabasePath, contentRoot);

    public string ResolveUiPath(string contentRoot) => Path.GetFullPath(UiPath, contentRoot);

    public string ResolveTemplatesPath(string contentRoot)
    {
        var path = Path.GetFullPath(TemplatesPath, contentRoot);
        if (Directory.Exists(path) || Path.IsPathRooted(TemplatesPath))
        {
            return path;
        }

        // `dotnet run` and tests use the project folder as content root; the build copies seeds/ next to the app.
        var beside = Path.GetFullPath(TemplatesPath, AppContext.BaseDirectory);
        return Directory.Exists(beside) ? beside : path;
    }

    public string ResolveFixturesPath(string contentRoot) => Path.GetFullPath(FixturesPath, contentRoot);
}

/// <summary>Settings for DevEcho:ForwardedHeaders.</summary>
public sealed class ForwardedHeadersSettings
{
    /// <summary>
    /// Takes the scheme, host name and client address from X-Forwarded-Proto, X-Forwarded-Host and X-Forwarded-For,
    /// so URLs we build (identity provider discovery documents, OAuth issuer, SAML ACS) say https:// and the name the
    /// browser used. The admin host check (AdminHosts) then applies to the forwarded host name.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Address ranges (CIDR, e.g. "10.0.0.0/8") of proxies whose X-Forwarded-* headers we believe.
    /// With this and <see cref="KnownProxies"/> both empty, headers from any address are believed: only do that when
    /// DevEcho can be reached through the proxy alone. Loopback is always believed.
    /// </summary>
    public string[] KnownNetworks { get; set; } = [];

    /// <summary>Addresses (e.g. "10.1.2.3") of proxies whose X-Forwarded-* headers we believe. See <see cref="KnownNetworks"/>.</summary>
    public string[] KnownProxies { get; set; } = [];
}
