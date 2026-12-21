using DevEcho.Server.Processing;
using Microsoft.AspNetCore.Http.Features;

namespace DevEcho.Server.Echo;

/// <summary>Parts of a response that don't fit the one-value-per-header model: cookies and trailers.</summary>
public static class ResponseExtras
{
    /// <summary>Each cookie goes out as its own Set-Cookie header (they can't be joined with commas).</summary>
    public static void WriteCookies(HttpContext http, ResponseData response)
    {
        if (response.Cookies.Count == 0)
        {
            return;
        }

        http.Response.Headers.Remove("Set-Cookie");
        foreach (var cookie in response.Cookies)
        {
            http.Response.Headers.Append("Set-Cookie", cookie);
        }
    }

    /// <summary>Sends trailers (gRPC status) where the connection supports them, i.e. HTTP/2 and later.</summary>
    public static void WriteTrailers(HttpContext http, ResponseData response)
    {
        if (response.Trailers.Count == 0 || http.Features.Get<IHttpResponseTrailersFeature>()?.Trailers is not { IsReadOnly: false } trailers)
        {
            return;
        }

        foreach (var (name, value) in response.Trailers)
        {
            trailers[name] = value;
        }
    }

    /// <summary>History keeps headers as one value each; cookies are listed one per line.</summary>
    public static void AddToHistoryHeaders(Dictionary<string, string> headers, ResponseData response)
    {
        if (response.Cookies.Count > 0)
        {
            headers["Set-Cookie"] = string.Join("\n", response.Cookies);
        }

        foreach (var (name, value) in response.Trailers)
        {
            headers.TryAdd($"{name} (trailer)", value);
        }
    }
}
