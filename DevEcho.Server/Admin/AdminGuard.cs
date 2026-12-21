using System.Net;
using DevEcho.Server.Mail;
using DevEcho.Server.Traffic;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace DevEcho.Server.Admin;

/// <summary>
/// Keeps the admin UI and API for the people running DevEcho, not for other websites they happen to visit.
/// <list type="bullet">
/// <item>Host check: a web page that points its own domain name at 127.0.0.1 (DNS rebinding) would otherwise be
/// "same origin" with us and could read everything. Only host names we know are accepted under the admin path;
/// mocks still answer any host name.</item>
/// <item>Cross-site writes: a POST, PUT or DELETE that a browser marks as coming from another site is refused,
/// unless that site is listed in CorsOrigins.</item>
/// <item>Safe content: everything under the admin path gets nosniff and SAMEORIGIN framing, and API answers
/// get a sandbox policy, so a captured file opened in a tab can't run script as the admin UI.</item>
/// </list>
/// </summary>
public static class AdminGuard
{
    /// <summary>Policy for API answers that don't set their own: no script, no plugins, can't be framed by other sites.</summary>
    public const string ApiContentSecurityPolicy =
        "sandbox; default-src 'none'; img-src 'self' data:; media-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'self'";

    public static WebApplication UseAdminGuard(this WebApplication app, DevEchoOptions settings)
    {
        var adminPath = settings.NormalizedAdminPath;
        var apiPath = adminPath + "/api";
        var healthPath = adminPath + "/health";

        // Mock identity providers: apps call these by any host name (a container's service name), from any origin.
        var identityPath = adminPath + "/idp";
        var hosts = AllowedHosts.Create(
            settings,
            app.Services.GetService<IOptions<MailOptions>>()?.Value.PublicHost,
            app.Services.GetService<IOptions<TrafficOptions>>()?.Value.PublicHost);

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (!request.Path.StartsWithSegments(adminPath) || request.Path.StartsWithSegments(identityPath))
            {
                await next(context);
                return;
            }

            if (!request.Path.StartsWithSegments(healthPath) && !hosts.Allows(request.Host.Host))
            {
                await Refuse(context,
                    $"The admin UI doesn't answer to the host name '{request.Host.Host}'. If that's how you reach DevEcho, " +
                    "add it to DevEcho__AdminHosts (for example DevEcho__AdminHosts__0=" + request.Host.Host + ").");
                return;
            }

            if (!IsSafeMethod(request.Method) && IsCrossSite(request, settings.CorsOrigins))
            {
                await Refuse(context,
                    "We refused a change that came from another website. If you call the admin API from a page on " +
                    "another origin on purpose, add that origin to DevEcho__CorsOrigins.");
                return;
            }

            var isApi = request.Path.StartsWithSegments(apiPath);
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers[HeaderNames.XContentTypeOptions] = "nosniff";
                if (!headers.ContainsKey(HeaderNames.XFrameOptions))
                {
                    headers[HeaderNames.XFrameOptions] = "SAMEORIGIN";
                }

                if (isApi && !headers.ContainsKey(HeaderNames.ContentSecurityPolicy))
                {
                    headers[HeaderNames.ContentSecurityPolicy] = ApiContentSecurityPolicy;
                }

                return Task.CompletedTask;
            });

            await next(context);
        });

        return app;
    }

    /// <summary>Types we show inline in a tab: pictures, PDF, audio, video and plain text. Anything else downloads.</summary>
    private static readonly string[] InlineTypes =
    [
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/avif", "image/bmp", "image/x-icon", "image/vnd.microsoft.icon",
        "application/pdf", "text/plain",
    ];

    /// <summary>True for content a browser can show without running anything (never HTML, SVG or XML).</summary>
    public static bool IsSafeInline(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';')[0].Trim();
        return InlineTypes.Any(t => mediaType.Equals(t, StringComparison.OrdinalIgnoreCase))
            || mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    /// <summary>
    /// True when a browser tells us the request came from another site: Sec-Fetch-Site says so, or an Origin header
    /// names another origin (older browsers). Tools such as curl send neither, so scripts keep working.
    /// </summary>
    public static bool IsCrossSite(HttpRequest request, IReadOnlyCollection<string> corsOrigins)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && corsOrigins.Any(o => o == "*" || string.Equals(o.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
        {
            return !site.Equals("same-origin", StringComparison.OrdinalIgnoreCase) && !site.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        if (origin.Length == 0)
        {
            return false;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
        {
            return true; // "null" (sandboxed pages, file://) and anything unreadable.
        }

        var originHost = originUri.IsDefaultPort ? originUri.Host : $"{originUri.Host}:{originUri.Port}";
        return !string.Equals(originHost, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Refuse(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        await context.Response.WriteAsJsonAsync(new { errorMessage = message });
    }

    /// <summary>Host names the admin path answers to.</summary>
    public sealed class AllowedHosts
    {
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        private bool _any;

        public static AllowedHosts Create(DevEchoOptions settings, params string?[] publicHosts)
        {
            var hosts = new AllowedHosts();
            hosts._names.Add("localhost");
            foreach (var name in new[] { Environment.MachineName, SafeHostName() }.Concat(publicHosts).Concat(settings.AdminHosts))
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var trimmed = name.Trim();
                if (trimmed == "*")
                {
                    hosts._any = true;
                }

                hosts._names.Add(trimmed);
            }

            return hosts;
        }

        /// <summary>
        /// Allowed: any IP address (a rebinding page always uses a domain name), localhost and *.localhost, this
        /// machine's name, the public host names configured for SMTP and the proxy, and DevEcho:AdminHosts.
        /// </summary>
        public bool Allows(string? host)
        {
            if (_any)
            {
                return true;
            }

            if (string.IsNullOrEmpty(host))
            {
                return false;
            }

            var bare = host.Trim('[', ']');
            if (IPAddress.TryParse(bare, out _))
            {
                return true;
            }

            if (_names.Contains(bare) || bare.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var name in _names)
            {
                if (name.StartsWith("*.", StringComparison.Ordinal) && bare.EndsWith(name[1..], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? SafeHostName()
        {
            try
            {
                return Dns.GetHostName();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
