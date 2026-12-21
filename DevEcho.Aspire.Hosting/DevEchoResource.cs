namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// The DevEcho container: mock HTTP server and admin UI (<see cref="HttpEndpoint"/>), SMTP inbox
/// (<see cref="SmtpEndpoint"/>) and debugging HTTP proxy (<see cref="ProxyEndpoint"/>).
/// </summary>
/// <remarks>
/// Pass the endpoints to other resources with <c>WithEnvironment</c>, or use the helpers:
/// <c>WithReference(devEcho)</c> (service discovery), <c>WithDevEchoProxy(devEcho)</c> and <c>WithDevEchoSmtp(devEcho)</c>.
/// </remarks>
public class DevEchoResource : ContainerResource, IResourceWithServiceDiscovery
{
    /// <summary>Name of the endpoint serving mocks, the admin UI and its API.</summary>
    public const string HttpEndpointName = "http";

    /// <summary>Name of the SMTP inbox's endpoint.</summary>
    public const string SmtpEndpointName = "smtp";

    /// <summary>Name of the debugging HTTP proxy's endpoint (the Traffic page).</summary>
    public const string ProxyEndpointName = "proxy";

    /// <summary>Port DevEcho serves HTTP on inside the container.</summary>
    public const int HttpTargetPort = 8080;

    /// <summary>Port the SMTP inbox listens on inside the container.</summary>
    public const int SmtpTargetPort = 2525;

    /// <summary>Port the HTTP proxy listens on inside the container.</summary>
    public const int ProxyTargetPort = 8888;

    private EndpointReference? _httpEndpoint;
    private EndpointReference? _smtpEndpoint;
    private EndpointReference? _proxyEndpoint;

    /// <summary>Creates the resource.</summary>
    /// <param name="name">The resource name; other containers reach DevEcho by it.</param>
    /// <param name="adminPath">Path the admin UI and API are served under, such as "/admin".</param>
    public DevEchoResource(string name, string adminPath = "/admin")
        : base(name)
    {
        AdminPath = NormalizeAdminPath(adminPath);
    }

    /// <summary>Path the admin UI and its API are served under ("/admin"). Mocks can't use paths below it.</summary>
    public string AdminPath { get; }

    /// <summary>Mocks, admin UI and API. Point an app's base URL for a mocked service here.</summary>
    public EndpointReference HttpEndpoint => _httpEndpoint ??= new(this, HttpEndpointName);

    /// <summary>The SMTP inbox: any sender, any recipient, no sign-in. Mail shows on the Inbox page.</summary>
    public EndpointReference SmtpEndpoint => _smtpEndpoint ??= new(this, SmtpEndpointName);

    /// <summary>The debugging HTTP proxy. Traffic through it shows on the Traffic page.</summary>
    public EndpointReference ProxyEndpoint => _proxyEndpoint ??= new(this, ProxyEndpointName);

    /// <summary>Base URL for mocks, such as http://localhost:5080. Same as <see cref="HttpEndpoint"/>'s URL.</summary>
    public ReferenceExpression BaseUrl => ReferenceExpression.Create($"{HttpEndpoint.Property(EndpointProperty.Url)}");

    /// <summary>The admin UI's URL, such as http://localhost:5080/admin.</summary>
    public ReferenceExpression AdminUrl => ReferenceExpression.Create($"{HttpEndpoint.Property(EndpointProperty.Url)}{AdminPath}");

    /// <summary>The admin API's base URL, such as http://localhost:5080/admin/api.</summary>
    public ReferenceExpression AdminApiUrl => ReferenceExpression.Create($"{HttpEndpoint.Property(EndpointProperty.Url)}{AdminPath}/api");

    /// <summary>Proxy URL for HTTP_PROXY and HTTPS_PROXY, such as http://localhost:8888.</summary>
    public ReferenceExpression ProxyUrl => ReferenceExpression.Create(
        $"http://{ProxyEndpoint.Property(EndpointProperty.Host)}:{ProxyEndpoint.Property(EndpointProperty.Port)}");

    /// <summary>The SMTP inbox's host name, as the resource reading it reaches it.</summary>
    public EndpointReferenceExpression SmtpHost => SmtpEndpoint.Property(EndpointProperty.Host);

    /// <summary>The SMTP inbox's port, as the resource reading it reaches it.</summary>
    public EndpointReferenceExpression SmtpPort => SmtpEndpoint.Property(EndpointProperty.Port);

    /// <summary>The SMTP inbox as a URL, such as smtp://localhost:2525.</summary>
    public ReferenceExpression SmtpUrl => ReferenceExpression.Create($"smtp://{SmtpHost}:{SmtpPort}");

    /// <summary>
    /// A URL below <see cref="BaseUrl"/>: <c>devEcho.Resource.UrlFor("/v3/mail/send")</c>. Handy when an app takes a full
    /// endpoint URL rather than a base URL.
    /// </summary>
    public ReferenceExpression UrlFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var suffix = path.Length == 0 || path.StartsWith('/') ? path : "/" + path;
        return ReferenceExpression.Create($"{HttpEndpoint.Property(EndpointProperty.Url)}{suffix}");
    }

    internal static string NormalizeAdminPath(string? path)
    {
        var trimmed = (path ?? string.Empty).Trim().Trim('/');
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("The admin path can't be empty or '/', because the root path is used for mocks.", nameof(path));
        }

        return "/" + trimmed;
    }
}
