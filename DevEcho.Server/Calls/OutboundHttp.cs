using System.Net.Http.Headers;
using System.Text;

namespace DevEcho.Server.Calls;

/// <summary>Helpers for the HTTP calls DevEcho makes to other systems (Webhook, Callback later, Proxy).</summary>
public static class OutboundHttp
{
    public const string ClientName = "devecho-outbound";

    /// <summary>Like <see cref="ClientName"/>, for URLs that hold a secret: HttpClient itself logs and traces nothing about the call.</summary>
    public const string QuietClientName = "devecho-outbound-quiet";

    /// <summary>Largest answer we read from another system (Proxy, Webhook, Callback later): 32 MB.</summary>
    public const int MaxResponseBytes = 32 * 1024 * 1024;

    public static HttpClient Client(IHttpClientFactory clients, bool secretUrl) => clients.CreateClient(secretUrl ? QuietClientName : ClientName);

    /// <summary>Builds a request with its secrets filled in.</summary>
    public static HttpRequestMessage Build(string method, string url, IReadOnlyCollection<KeyValuePair<string, string>> headers, string? body, OutgoingSecrets secrets)
    {
        var contentType = headers.LastOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;
        return Build(method, secrets.Fill(url, SecretPlace.Url), secrets.Fill(headers),
            Utf8(body is null ? null : secrets.Fill(body, OutgoingSecrets.PlaceInBody(contentType, body))));
    }

    /// <summary>Builds a request. Content headers (Content-Type etc.) go on the body, the rest on the request.</summary>
    public static HttpRequestMessage Build(string method, string url, IEnumerable<KeyValuePair<string, string>> headers, byte[]? body, string? contentType = null)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new Processing.ProcessorException($"'{url}' is not an absolute http(s) URL.");
        }

        var message = new HttpRequestMessage(new HttpMethod(method.Trim().ToUpperInvariant()), uri);
        if (body is { Length: > 0 } || contentType is not null)
        {
            message.Content = new ByteArrayContent(body ?? []);
            if (contentType is not null && MediaTypeHeaderValue.TryParse(contentType, out var parsed))
            {
                message.Content.Headers.ContentType = parsed;
            }
        }

        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            {
                message.Content ??= new ByteArrayContent([]);
                message.Content.Headers.Remove(name);
                message.Content.Headers.TryAddWithoutValidation(name, value);
            }
            else
            {
                message.Headers.Remove(name);
                message.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return message;
    }

    public static Dictionary<string, string> Headers(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            headers[name] = string.Join(", ", values);
        }

        return headers;
    }

    public static Dictionary<string, string> Headers(HttpRequestMessage request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Content is null ? request.Headers : request.Headers.Concat(request.Content.Headers))
        {
            headers[name] = string.Join(", ", values);
        }

        return headers;
    }

    public static byte[]? Utf8(string? text) => string.IsNullOrEmpty(text) ? null : Encoding.UTF8.GetBytes(text);
}
