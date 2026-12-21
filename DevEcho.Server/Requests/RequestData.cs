namespace DevEcho.Server.Requests;

/// <summary>The serialized form of an incoming request, handed to every processor.</summary>
public sealed class RequestData
{
    public string Id { get; init; } = Guid.CreateVersion7().ToString("N");
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    public required string Method { get; init; }
    public required string Path { get; init; }
    public string QueryString { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string[]> Query { get; init; } = new Dictionary<string, string[]>();

    /// <summary>Header names are lower-case; repeated headers are joined with ", ".</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string?> Route { get; set; } = new Dictionary<string, string?>();
    public string? ContentType { get; init; }
    /// <summary>The body decoded as UTF-8 text (what templates and conditions see).</summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>The raw body bytes, exactly as received.</summary>
    public byte[] BodyBytes { get; init; } = [];

    /// <summary>Form fields, when the body is form-urlencoded or multipart.</summary>
    public IReadOnlyDictionary<string, string[]>? Form { get; init; }

    public string? RemoteIp { get; init; }

    /// <summary>
    /// "http" or "https" as the caller sees it. Behind a reverse proxy this is the proxy's X-Forwarded-Proto when
    /// DevEcho:ForwardedHeaders is on, otherwise the scheme of the connection to us.
    /// </summary>
    public string Scheme { get; init; } = "http";

    /// <summary>Host name (and port, when not the default) as the caller sees it; X-Forwarded-Host under the same rule.</summary>
    public string Host { get; init; } = "localhost";
}
