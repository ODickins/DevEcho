using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http.Features;

namespace DevEcho.Server.Echo;

/// <summary>
/// A request built in the UI (Test and Debug), as the HttpContext it would arrive in. <see cref="EchoHandler"/> then
/// treats it like any other request; what it sends back is kept in memory for the UI to show.
/// </summary>
public static class SimulatedRequest
{
    public static HttpContext Create(
        string method,
        string path,
        string queryString,
        IEnumerable<KeyValuePair<string, string>> headers,
        string? body,
        HttpContext sentBy,
        CancellationToken cancellationToken)
    {
        var http = new DefaultHttpContext();
        var connection = new SimulatedConnection { RequestAborted = cancellationToken };
        http.Features.Set<IHttpRequestLifetimeFeature>(connection);

        var request = http.Request;
        request.Method = method;
        request.Path = PathString.FromUriComponent(path);
        request.QueryString = new QueryString(queryString);
        request.Scheme = sentBy.Request.Scheme;
        request.Protocol = sentBy.Request.Protocol;
        request.Host = sentBy.Request.Host;
        http.Connection.RemoteIpAddress = sentBy.Connection.RemoteIpAddress ?? IPAddress.Loopback;

        foreach (var group in headers.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            request.Headers[group.Key] = group.Select(h => h.Value).ToArray();
        }

        var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
        request.Body = new MemoryStream(bytes);
        request.ContentLength = bytes.Length > 0 ? bytes.Length : null;
        http.Response.Body = new MemoryStream();
        return http;
    }

    public static bool Is(HttpContext http) => http.Features.Get<IHttpRequestLifetimeFeature>() is SimulatedConnection;

    /// <summary>True when the flow closed the connection on the caller (a fault) instead of finishing its answer.</summary>
    public static bool ConnectionClosed(HttpContext http) => http.Features.Get<IHttpRequestLifetimeFeature>() is SimulatedConnection { Closed: true };

    /// <summary>The response body bytes that reached the caller.</summary>
    public static byte[] ReceivedBody(HttpContext http) => ((MemoryStream)http.Response.Body).ToArray();

    private sealed class SimulatedConnection : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        public bool Closed { get; private set; }
        public void Abort() => Closed = true;
    }
}
