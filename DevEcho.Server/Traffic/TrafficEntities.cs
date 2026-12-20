namespace DevEcho.Server.Traffic;

/// <summary>Session kinds on the Traffic page.</summary>
public static class TrafficKinds
{
    /// <summary>A plain http:// request sent through the proxy.</summary>
    public const string Http = "http";

    /// <summary>An https:// request we decrypted (decryption was on).</summary>
    public const string Https = "https";

    /// <summary>A CONNECT tunnel we passed through without decrypting: host, port, timing and bytes only.</summary>
    public const string Tunnel = "tunnel";

    /// <summary>A recorded request sent again from the Traffic page.</summary>
    public const string Replay = "replay";
}

public static class TrafficStates
{
    public const string Open = "open";
    public const string Done = "done";
    public const string Failed = "failed";
}

/// <summary>
/// One request and response through the proxy, or one tunnel we didn't decrypt. Ids are UUIDv7, so newest sorts last.
/// The row is written when the request arrives and again as it progresses, so the Traffic page shows it live.
/// </summary>
public sealed class TrafficSession
{
    public Guid Id { get; set; }

    public DateTime StartedAt { get; set; }

    /// <summary><see cref="TrafficKinds"/>.</summary>
    public string Kind { get; set; } = TrafficKinds.Http;

    /// <summary><see cref="TrafficStates"/>.</summary>
    public string State { get; set; } = TrafficStates.Open;

    /// <summary>Requests that came through the same decrypted tunnel share this id.</summary>
    public Guid? ConnectionId { get; set; }

    /// <summary>Source: the address of the app that connected to us.</summary>
    public string? ClientIp { get; set; }

    public int? ClientPort { get; set; }

    /// <summary>The site the app was trying to reach, lower case.</summary>
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    /// <summary>Destination: the address we actually connected to.</summary>
    public string? ServerIp { get; set; }

    public string? Method { get; set; }

    /// <summary>Full URL (https://host/path?query), or host:port for a tunnel.</summary>
    public string? Url { get; set; }

    public string? HttpVersion { get; set; }

    public int? StatusCode { get; set; }

    public string? ReasonPhrase { get; set; }

    /// <summary>"websocket" or "sse" when the session carries frames.</summary>
    public string? Upgrade { get; set; }

    public string? RequestContentType { get; set; }

    public string? ResponseContentType { get; set; }

    public long RequestBodySize { get; set; }

    public long ResponseBodySize { get; set; }

    public bool RequestBodyTruncated { get; set; }

    public bool ResponseBodyTruncated { get; set; }

    /// <summary>Bytes from the app to the server (whole tunnel, or request head and body).</summary>
    public long BytesSent { get; set; }

    /// <summary>Bytes from the server back to the app.</summary>
    public long BytesReceived { get; set; }

    public double? ConnectMs { get; set; }

    public double? TlsMs { get; set; }

    /// <summary>From the request arriving to the response head arriving.</summary>
    public double? TimeToFirstByteMs { get; set; }

    public double? DurationMs { get; set; }

    private int _frameCount;

    /// <summary>Frames recorded so far.</summary>
    public int FrameCount { get => _frameCount; set => _frameCount = value; }

    /// <summary>Counts one more frame (both directions of a WebSocket record at once).</summary>
    public int AddFrame() => Interlocked.Increment(ref _frameCount);

    public string? Error { get; set; }

    /// <summary>Headers as JSON: [{"name":..,"value":..}], in the order they were sent.</summary>
    public string? RequestHeaders { get; set; }

    public string? ResponseHeaders { get; set; }

    public byte[]? RequestBody { get; set; }

    public byte[]? ResponseBody { get; set; }

    public TrafficSession Snapshot() => (TrafficSession)MemberwiseClone();
}

/// <summary>One WebSocket frame or server-sent event inside a session.</summary>
public sealed class TrafficFrame
{
    public Guid Id { get; set; }

    public Guid SessionId { get; set; }

    /// <summary>1, 2, 3… within the session, in the order the frames passed (ids alone can tie within a millisecond).</summary>
    public int Sequence { get; set; }

    public DateTime At { get; set; }

    /// <summary>"sent" (app to server) or "received".</summary>
    public string Direction { get; set; } = "received";

    /// <summary>text, binary, close, ping, pong, continuation or event.</summary>
    public string Type { get; set; } = "text";

    public int Size { get; set; }

    public bool Truncated { get; set; }

    public byte[] Payload { get; set; } = [];
}

/// <summary>Host lists saved from the Traffic page. One row (Id 1).</summary>
public sealed class TrafficSettingsRow
{
    public int Id { get; set; } = 1;

    /// <summary>JSON array of host patterns.</summary>
    public string IncludeHosts { get; set; } = "[]";

    public string ExcludeHosts { get; set; } = "[]";
}
