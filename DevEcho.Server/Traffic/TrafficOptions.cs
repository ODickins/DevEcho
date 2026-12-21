namespace DevEcho.Server.Traffic;

/// <summary>
/// Settings for the debugging HTTP proxy (the Traffic page), bound from "DevEcho:HttpProxy".
/// In Docker, set them with environment variables such as <c>DevEcho__HttpProxy__Port=8888</c>.
/// </summary>
public sealed class TrafficOptions
{
    public const string SectionName = "DevEcho:HttpProxy";

    /// <summary>
    /// Clients that may use the proxy, as address ranges ("10.0.0.0/8") or single addresses. The default allows this
    /// machine and private networks (Docker, Kubernetes, your LAN) but not the internet. "*" allows anyone.
    /// </summary>
    public string[] AllowedClients { get; set; } =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "fc00::/7", "fe80::/10"];

    /// <summary>Most client connections the proxy serves at once; more wait to be accepted.</summary>
    public int MaxConnections { get; set; } = 512;

    /// <summary>Most connections one client address may have open at once.</summary>
    public int MaxConnectionsPerClient { get; set; } = 128;

    /// <summary>A passed-through tunnel or WebSocket with no bytes either way for this long is closed.</summary>
    public TimeSpan TunnelIdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Turns the proxy listener on. Without it the Traffic page only shows what was recorded earlier.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Port the proxy listens on. Point HTTP_PROXY / HTTPS_PROXY at it.</summary>
    public int Port { get; set; } = 8888;

    /// <summary>
    /// Host name or IP address apps use to reach the proxy, when it isn't localhost: a Kubernetes LoadBalancer IP,
    /// an ingress name, a server's DNS name. Shown in Connection settings and in the copy-paste examples.
    /// </summary>
    public string? PublicHost { get; set; }

    /// <summary>Port apps connect to, when it differs from <see cref="Port"/>.</summary>
    public int? PublicPort { get; set; }

    /// <summary>How long recorded traffic is kept. Zero or negative keeps it forever. Cleanup runs with history cleanup's interval.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Request and response bodies larger than this (in bytes) are cut short in what we record. Traffic itself is never cut.</summary>
    public int MaxCapturedBodyLength { get; set; } = 1024 * 1024;

    /// <summary>Most WebSocket and server-sent event frames we record for one session.</summary>
    public int MaxFramesPerSession { get; set; } = 2000;

    /// <summary>Most bytes we record from one frame.</summary>
    public int MaxFramePayload { get; set; } = 64 * 1024;

    /// <summary>Minutes the Traffic page offers first when you turn decryption on.</summary>
    public int DefaultDecryptMinutes { get; set; } = 15;

    /// <summary>Longest decryption can be switched on for in one go.</summary>
    public int MaxDecryptMinutes { get; set; } = 480;

    /// <summary>
    /// Hosts to record, such as "api.example.com" or "*.example.com". Empty records every host.
    /// The Traffic page can change the list; its saved list wins over this one.
    /// </summary>
    public string[] IncludeHosts { get; set; } = [];

    /// <summary>Hosts we pass through untouched and never record. Wins over <see cref="IncludeHosts"/>.</summary>
    public string[] ExcludeHosts { get; set; } = [];

    /// <summary>
    /// While decrypting, accept any certificate from the real server (self-signed dev servers). Off by default, so a
    /// bad upstream certificate shows up as a 502 on the Traffic page instead of being hidden.
    /// </summary>
    public bool IgnoreUpstreamCertificateErrors { get; set; }

    /// <summary>How long we wait to connect to the real server.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a kept-alive client connection may sit idle between requests.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long we wait for the real server to start answering a request.</summary>
    public TimeSpan ResponseTimeout { get; set; } = TimeSpan.FromMinutes(5);
}
