using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>Points other resources at DevEcho's mocks, SMTP inbox and HTTP proxy.</summary>
public static class DevEchoReferenceExtensions
{
    /// <summary>
    /// Sets an environment variable to a DevEcho URL, for an app setting that holds a mocked service's base URL:
    /// <c>.WithDevEchoUrl(devEcho, "Stripe__BaseUrl")</c>, or with a path, <c>.WithDevEchoUrl(devEcho, "Sms__Endpoint", "/sms/json")</c>.
    /// </summary>
    /// <param name="builder">The resource that calls the mocks.</param>
    /// <param name="devEcho">The DevEcho resource.</param>
    /// <param name="variable">Environment variable to set, such as "Stripe__BaseUrl".</param>
    /// <param name="path">Optional path after the base URL.</param>
    public static IResourceBuilder<T> WithDevEchoUrl<T>(this IResourceBuilder<T> builder, IResourceBuilder<DevEchoResource> devEcho, string variable, string path = "")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(devEcho);
        ArgumentException.ThrowIfNullOrWhiteSpace(variable);

        return builder
            .WithEnvironment(variable, devEcho.Resource.UrlFor(path ?? string.Empty))
            .WithReferenceRelationship(devEcho.Resource);
    }

    /// <summary>
    /// Sends the resource's mail to DevEcho's SMTP inbox by setting its SMTP host and port settings
    /// (by default <c>Smtp__Host</c> and <c>Smtp__Port</c>, which bind to <c>Smtp:Host</c> and <c>Smtp:Port</c>).
    /// </summary>
    /// <param name="builder">The resource that sends mail.</param>
    /// <param name="devEcho">The DevEcho resource.</param>
    /// <param name="hostVariable">Environment variable for the host name.</param>
    /// <param name="portVariable">Environment variable for the port.</param>
    public static IResourceBuilder<T> WithDevEchoSmtp<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<DevEchoResource> devEcho,
        string hostVariable = "Smtp__Host",
        string portVariable = "Smtp__Port")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(devEcho);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostVariable);
        ArgumentException.ThrowIfNullOrWhiteSpace(portVariable);

        return builder
            .WithEnvironment(hostVariable, devEcho.Resource.SmtpHost)
            .WithEnvironment(portVariable, devEcho.Resource.SmtpPort)
            .WithReferenceRelationship(devEcho.Resource);
    }

    /// <summary>
    /// Routes the resource's outgoing HTTP and HTTPS calls through DevEcho's debugging proxy, so they show on the Traffic
    /// page. Sets <c>HTTP_PROXY</c>, <c>HTTPS_PROXY</c> and <c>NO_PROXY</c> (and their lower-case forms), which .NET's
    /// HttpClient, Node, Python, Go and curl all read.
    /// </summary>
    /// <param name="builder">The resource whose calls to capture.</param>
    /// <param name="devEcho">The DevEcho resource.</param>
    /// <param name="noProxy">
    /// Hosts that skip the proxy, comma separated. The default skips this machine, so calls to the Aspire dashboard and
    /// other local resources go direct. Pass "" to send everything through the proxy.
    /// </param>
    /// <remarks>
    /// HTTPS passes through untouched unless you switch on decryption on the Traffic page; the resource then has to
    /// trust DevEcho's CA certificate, which the Traffic page offers for download.
    /// Add <c>.WaitFor(devEcho)</c> so the resource doesn't call out before the proxy is listening.
    /// </remarks>
    public static IResourceBuilder<T> WithDevEchoProxy<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<DevEchoResource> devEcho,
        string noProxy = "localhost,127.0.0.1,::1")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(devEcho);

        var proxyUrl = devEcho.Resource.ProxyUrl;
        builder
            .WithEnvironment("HTTP_PROXY", proxyUrl)
            .WithEnvironment("HTTPS_PROXY", proxyUrl)
            .WithEnvironment("http_proxy", proxyUrl)
            .WithEnvironment("https_proxy", proxyUrl);

        if (!string.IsNullOrEmpty(noProxy))
        {
            builder
                .WithEnvironment("NO_PROXY", noProxy)
                .WithEnvironment("no_proxy", noProxy);
        }

        return builder.WithReferenceRelationship(devEcho.Resource);
    }
}
