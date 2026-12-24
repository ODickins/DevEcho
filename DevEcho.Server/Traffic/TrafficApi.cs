using DevEcho.Server.Admin;
using System.IO.Compression;
using System.Text.Json;
using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Traffic;

public sealed record TrafficCaDto(string Subject, DateTime NotAfter, string Thumbprint);

/// <param name="Port">Port we listen on inside the container.</param>
/// <param name="PublicHost">Host apps should use (DevEcho:HttpProxy:PublicHost), or null for localhost.</param>
/// <param name="PublicPort">Port apps should use: DevEcho:HttpProxy:PublicPort, or <paramref name="Port"/>.</param>
/// <param name="ServerTime">Our clock, so the page's countdown doesn't depend on the browser's.</param>
public sealed record TrafficInfoDto(
    bool Enabled, int Port, string? PublicHost, int PublicPort, bool Listening, string? Error,
    bool Decrypting, DateTimeOffset? DecryptUntil, int DefaultDecryptMinutes, int MaxDecryptMinutes,
    TimeSpan Retention, int MaxCapturedBodyLength, IReadOnlyList<string> IncludeHosts, IReadOnlyList<string> ExcludeHosts,
    bool IgnoreUpstreamCertificateErrors, TrafficCaDto? Ca, string? CaError, int OpenConnections, DateTimeOffset ServerTime);

public sealed record TrafficSummaryDto(
    Guid Id, DateTime StartedAt, string Kind, string State, string? ClientIp, string Host, int Port, string? ServerIp,
    string? Method, string? Url, int? StatusCode, string? Upgrade, string? ResponseContentType,
    long RequestBodySize, long ResponseBodySize, long BytesSent, long BytesReceived, double? DurationMs, int FrameCount, string? Error);

/// <param name="Page">The page these are from, when a page number was asked for: the last one when that is past the end.</param>
public sealed record TrafficPageDto(IReadOnlyList<TrafficSummaryDto> Items, Guid? NextBeforeId, int Total, int? Page = null);

public sealed record TrafficHeaderDto(string Name, string Value);

/// <summary>A recorded body. Data is base64; when we could undo its Content-Encoding (gzip, deflate, br) it is the decoded body.</summary>
public sealed record TrafficBodyDto(string? Data, long Size, string? ContentType, bool Truncated, string? Encoding, bool Decoded);

public sealed record TrafficDetailDto(
    Guid Id, DateTime StartedAt, string Kind, string State, Guid? ConnectionId,
    string? ClientIp, int? ClientPort, string Host, int Port, string? ServerIp,
    string? Method, string? Url, string? HttpVersion, int? StatusCode, string? ReasonPhrase, string? Upgrade,
    long BytesSent, long BytesReceived, double? ConnectMs, double? TlsMs, double? TimeToFirstByteMs, double? DurationMs,
    int FrameCount, string? Error,
    IReadOnlyList<TrafficHeaderDto> RequestHeaders, IReadOnlyList<TrafficHeaderDto> ResponseHeaders,
    TrafficBodyDto RequestBody, TrafficBodyDto ResponseBody, Guid? NewerId, Guid? OlderId);

public sealed record TrafficFrameDto(Guid Id, int Sequence, DateTime At, string Direction, string Type, int Size, bool Truncated, string Data);

public sealed record TrafficFramesDto(IReadOnlyList<TrafficFrameDto> Items, int? NextAfter);

public sealed record TrafficDecryptInput(int? Minutes);

public sealed record TrafficHostsInput(string[]? IncludeHosts, string[]? ExcludeHosts);

/// <summary>The Traffic API, under {AdminPath}/api/traffic.</summary>
public static class TrafficApi
{
    public const string ReplayClientName = "devecho-traffic-replay";
    private const int MaxDecodedLength = 16 * 1024 * 1024;

    private static readonly HashSet<string> NotReplayed = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authorization",
        "Upgrade", "Expect", "TE", "Trailer",
    };

    public static IEndpointRouteBuilder MapTrafficApi(this IEndpointRouteBuilder app, string adminPath)
    {
        var traffic = app.MapGroup(adminPath + "/api/traffic");

        traffic.MapGet("/info", Info);

        traffic.MapPost("/decrypt", (TrafficDecryptInput input, TrafficDecryption decryption, TrafficCertificates certificates,
            TrafficHostRules rules, IOptions<TrafficOptions> options, TrafficProxyStatus status, TimeProvider time) =>
        {
            var o = options.Value;
            var minutes = input.Minutes ?? o.DefaultDecryptMinutes;
            if (minutes < 1 || minutes > o.MaxDecryptMinutes)
            {
                return Error($"Choose between 1 and {o.MaxDecryptMinutes} minutes.");
            }

            if (certificates.Ca is null)
            {
                return Error(certificates.CaError ?? "We have no CA to issue certificates with.");
            }

            decryption.Start(TimeSpan.FromMinutes(minutes));
            return Results.Ok(Info(options, status, decryption, certificates, rules, time));
        });

        traffic.MapDelete("/decrypt", (TrafficDecryption decryption, TrafficCertificates certificates, TrafficHostRules rules,
            IOptions<TrafficOptions> options, TrafficProxyStatus status, TimeProvider time) =>
        {
            decryption.Stop();
            return Results.Ok(Info(options, status, decryption, certificates, rules, time));
        });

        traffic.MapPut("/hosts", async (TrafficHostsInput input, TrafficDbContext db, TrafficDecryption decryption, TrafficCertificates certificates,
            TrafficHostRules rules, IOptions<TrafficOptions> options, TrafficProxyStatus status, TimeProvider time, CancellationToken ct) =>
        {
            var include = input.IncludeHosts ?? [];
            var exclude = input.ExcludeHosts ?? [];
            var problem = include.Concat(exclude).Select(TrafficHostRules.Problem).FirstOrDefault(p => p is not null);
            if (problem is not null)
            {
                return Error(problem);
            }

            await rules.SaveAsync(db, include, exclude, ct);
            return Results.Ok(Info(options, status, decryption, certificates, rules, time));
        });

        // Our development CA, to add to a developer machine's trust store, so decrypted HTTPS is accepted.
        traffic.MapGet("/ca.crt", (TrafficCertificates certificates) => certificates.CaPem is { } pem
            ? Results.File(System.Text.Encoding.ASCII.GetBytes(pem), "application/x-x509-ca-cert", "devecho-ca.crt")
            : NotFound(certificates.CaError ?? "We have no CA certificate."));

        // A new CA, for when the old key may have been copied. Apps must trust the new one; SMTP STARTTLS picks it up on restart.
        traffic.MapPost("/ca/regenerate", (TrafficCertificates certificates) =>
        {
            try
            {
                certificates.RegenerateCa();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                return Results.Json(new { errorMessage = $"We couldn't make a new CA: {ex.Message}" }, statusCode: StatusCodes.Status500InternalServerError);
            }

            return Results.Ok(new
            {
                message = "We made a new development CA. Download it and trust it again on every machine; restart DevEcho so SMTP STARTTLS uses it too.",
            });
        });

        traffic.MapGet("/sessions", async (TrafficDbContext db, string? host, string? clientIp, string? serverIp, Guid? beforeId, Guid? upToId, int? page, int? take, CancellationToken ct) =>
        {
            var pageSize = Math.Clamp(take ?? 100, 1, 500);
            var query = Filter(db.Sessions.AsNoTracking(), host, clientIp, serverIp);
            // Numbered pages shift down with every new arrival, so whoever pages through them can pin the newest one.
            if (upToId is { } upTo)
            {
                query = query.Where(s => s.Id <= upTo);
            }

            var total = await query.CountAsync(ct);
            var (shownPage, skip) = PageNumbers.Locate(page, total, pageSize);
            if (beforeId is { } before)
            {
                query = query.Where(s => s.Id < before);
            }

            var items = await query
                .OrderByDescending(s => s.Id)
                .Skip(skip)
                .Take(pageSize + 1)
                .Select(s => new TrafficSummaryDto(
                    s.Id, s.StartedAt, s.Kind, s.State, s.ClientIp, s.Host, s.Port, s.ServerIp, s.Method, s.Url, s.StatusCode,
                    s.Upgrade, s.ResponseContentType, s.RequestBodySize, s.ResponseBodySize, s.BytesSent, s.BytesReceived,
                    s.DurationMs, s.FrameCount, s.Error))
                .ToListAsync(ct);

            var hasMore = items.Count > pageSize;
            if (hasMore)
            {
                items.RemoveAt(items.Count - 1);
            }

            return new TrafficPageDto(items, hasMore ? items[^1].Id : null, total, shownPage);
        });

        traffic.MapGet("/sessions/{id:guid}", async (Guid id, string? host, string? clientIp, string? serverIp, TrafficDbContext db, CancellationToken ct) =>
        {
            var s = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null)
            {
                return NotFound();
            }

            var scope = Filter(db.Sessions.AsNoTracking(), host, clientIp, serverIp);
            var newerId = await scope.Where(x => x.Id > id).OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var olderId = await scope.Where(x => x.Id < id).OrderByDescending(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var requestHeaders = Headers(s.RequestHeaders);
            var responseHeaders = Headers(s.ResponseHeaders);

            return Results.Ok(new TrafficDetailDto(
                s.Id, s.StartedAt, s.Kind, s.State, s.ConnectionId, s.ClientIp, s.ClientPort, s.Host, s.Port, s.ServerIp,
                s.Method, s.Url, s.HttpVersion, s.StatusCode, s.ReasonPhrase, s.Upgrade, s.BytesSent, s.BytesReceived,
                s.ConnectMs, s.TlsMs, s.TimeToFirstByteMs, s.DurationMs, s.FrameCount, s.Error,
                requestHeaders, responseHeaders,
                Body(s.RequestBody, s.RequestBodySize, s.RequestContentType, s.RequestBodyTruncated, requestHeaders),
                Body(s.ResponseBody, s.ResponseBodySize, s.ResponseContentType, s.ResponseBodyTruncated, responseHeaders),
                newerId, olderId));
        });

        // The body as bytes (decoded when we can), for Download.
        traffic.MapGet("/sessions/{id:guid}/body/{part}", async (Guid id, string part, TrafficDbContext db, CancellationToken ct) =>
        {
            if (part is not ("request" or "response"))
            {
                return Error("part must be request or response.");
            }

            var s = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null)
            {
                return NotFound();
            }

            var request = part == "request";
            var raw = request ? s.RequestBody : s.ResponseBody;
            var headers = Headers(request ? s.RequestHeaders : s.ResponseHeaders);
            var (bytes, _) = Decode(raw ?? [], request ? s.RequestBodyTruncated : s.ResponseBodyTruncated, Encoding(headers));
            var type = (request ? s.RequestContentType : s.ResponseContentType) ?? "application/octet-stream";
            return Results.File(bytes, type, $"{part}-{id}.bin");
        });

        traffic.MapGet("/sessions/{id:guid}/frames", async (Guid id, int? after, int? take, TrafficDbContext db, CancellationToken ct) =>
        {
            var pageSize = Math.Clamp(take ?? 500, 1, 2000);
            var query = db.Frames.AsNoTracking().Where(f => f.SessionId == id);
            if (after is { } a)
            {
                query = query.Where(f => f.Sequence > a);
            }

            var frames = await query.OrderBy(f => f.Sequence).Take(pageSize + 1).ToListAsync(ct);
            var hasMore = frames.Count > pageSize;
            if (hasMore)
            {
                frames.RemoveAt(frames.Count - 1);
            }

            var items = frames.Select(f => new TrafficFrameDto(f.Id, f.Sequence, f.At, f.Direction, f.Type, f.Size, f.Truncated, Convert.ToBase64String(f.Payload))).ToList();
            return new TrafficFramesDto(items, items.Count > 0 ? items[^1].Sequence : after);
        });

        traffic.MapDelete("/sessions", async (TrafficDbContext db, CancellationToken ct) =>
        {
            await db.Frames.ExecuteDeleteAsync(ct);
            var deleted = await db.Sessions.ExecuteDeleteAsync(ct);
            return Results.Ok(new { deleted });
        });

        traffic.MapPost("/sessions/{id:guid}/replay", Replay);

        return app;
    }

    private static TrafficInfoDto Info(
        IOptions<TrafficOptions> options, TrafficProxyStatus status, TrafficDecryption decryption,
        TrafficCertificates certificates, TrafficHostRules rules, TimeProvider time)
    {
        var o = options.Value;
        var ca = certificates.Ca;
        var port = status.Listening ? status.Port : o.Port;
        var until = decryption.Until;
        return new TrafficInfoDto(
            o.Enabled, port, string.IsNullOrWhiteSpace(o.PublicHost) ? null : o.PublicHost.Trim(), o.PublicPort ?? o.Port,
            status.Listening, status.Error, until is not null, until, o.DefaultDecryptMinutes, o.MaxDecryptMinutes,
            o.Retention, o.MaxCapturedBodyLength, rules.Include, rules.Exclude, o.IgnoreUpstreamCertificateErrors,
            ca is null ? null : new TrafficCaDto(ca.Subject, ca.NotAfter.ToUniversalTime(), ca.Thumbprint),
            certificates.CaError, status.OpenConnections, time.GetUtcNow());
    }

    /// <summary>Host (part of the name), source IP and destination IP (start of the address). Nothing more, on purpose.</summary>
    private static IQueryable<TrafficSession> Filter(IQueryable<TrafficSession> query, string? host, string? clientIp, string? serverIp)
    {
        if (!string.IsNullOrWhiteSpace(host))
        {
            var h = host.Trim().ToLowerInvariant();
            query = query.Where(s => s.Host.Contains(h));
        }

        if (!string.IsNullOrWhiteSpace(clientIp))
        {
            var ip = clientIp.Trim();
            query = query.Where(s => s.ClientIp != null && s.ClientIp.StartsWith(ip));
        }

        if (!string.IsNullOrWhiteSpace(serverIp))
        {
            var ip = serverIp.Trim();
            query = query.Where(s => s.ServerIp != null && s.ServerIp.StartsWith(ip));
        }

        return query;
    }

    private static List<TrafficHeaderDto> Headers(string? json) =>
        string.IsNullOrEmpty(json)
            ? []
            : JsonSerializer.Deserialize<List<TrafficHeaderDto>>(json, JsonSerializerOptions.Web) ?? [];

    private static string? Encoding(IEnumerable<TrafficHeaderDto> headers) =>
        headers.FirstOrDefault(h => string.Equals(h.Name, "Content-Encoding", StringComparison.OrdinalIgnoreCase))?.Value.Trim().ToLowerInvariant();

    private static TrafficBodyDto Body(byte[]? raw, long size, string? contentType, bool truncated, IReadOnlyList<TrafficHeaderDto> headers)
    {
        var encoding = Encoding(headers);
        if (raw is null || raw.Length == 0)
        {
            return new TrafficBodyDto(null, size, contentType, truncated, encoding, false);
        }

        var (bytes, decoded) = Decode(raw, truncated, encoding);
        return new TrafficBodyDto(Convert.ToBase64String(bytes), decoded ? bytes.Length : size, contentType, truncated, encoding, decoded);
    }

    /// <summary>Undoes gzip, deflate or br when we kept the whole body. Anything else, or a failure, gives the bytes as sent.</summary>
    internal static (byte[] Bytes, bool Decoded) Decode(byte[] raw, bool truncated, string? encoding)
    {
        if (truncated || raw.Length == 0 || encoding is null or "" or "identity")
        {
            return (raw, false);
        }

        try
        {
            using var input = new MemoryStream(raw);
            using Stream? decoder = encoding switch
            {
                "gzip" or "x-gzip" => new GZipStream(input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(input, CompressionMode.Decompress),
                "br" => new BrotliStream(input, CompressionMode.Decompress),
                _ => null,
            };
            if (decoder is null)
            {
                return (raw, false);
            }

            using var output = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = decoder.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxDecodedLength)
                {
                    return (raw, false);
                }
            }

            return (output.ToArray(), true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return (raw, false);
        }
    }

    /// <summary>Sends a recorded request again, straight to the server (not through the proxy), and records the result.</summary>
    private static async Task<IResult> Replay(
        Guid id, TrafficDbContext db, IHttpClientFactory clients, IOptions<TrafficOptions> options,
        TimeProvider time, CancellationToken ct)
    {
        var s = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null)
        {
            return NotFound();
        }

        if (s.Kind == TrafficKinds.Tunnel || s.Method is null or "CONNECT" || s.Url is null)
        {
            return Error("We only saw an encrypted tunnel here, not a request, so there is nothing to replay. Turn decryption on to record requests.");
        }

        if (s.Upgrade == "websocket")
        {
            return Error("We can't replay a WebSocket connection.");
        }

        if (s.RequestBodyTruncated)
        {
            return Error($"We only kept the first {options.Value.MaxCapturedBodyLength:N0} bytes of this request's body, so we can't send it again exactly.");
        }

        var headers = Headers(s.RequestHeaders);
        using var message = new HttpRequestMessage(new HttpMethod(s.Method), s.Url);
        if (s.RequestBody is { Length: > 0 } body)
        {
            message.Content = new ByteArrayContent(body);
        }

        foreach (var header in headers.Where(h => !NotReplayed.Contains(h.Name)))
        {
            if (!message.Headers.TryAddWithoutValidation(header.Name, header.Value))
            {
                message.Content ??= new ByteArrayContent([]);
                message.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        }

        var uri = message.RequestUri!;
        var replay = new TrafficSession
        {
            Id = OrderedId.New(),
            StartedAt = time.GetUtcNow().UtcDateTime,
            Kind = TrafficKinds.Replay,
            State = TrafficStates.Open,
            ClientIp = "DevEcho",
            Host = uri.Host.ToLowerInvariant(),
            Port = uri.Port,
            Method = s.Method,
            Url = s.Url,
            HttpVersion = "HTTP/1.1",
            RequestHeaders = s.RequestHeaders,
            RequestContentType = s.RequestContentType,
            RequestBody = s.RequestBody,
            RequestBodySize = s.RequestBodySize,
            BytesSent = s.RequestBodySize,
        };

        var started = time.GetTimestamp();
        try
        {
            var client = clients.CreateClient(ReplayClientName);
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            replay.TimeToFirstByteMs = Math.Round(time.GetElapsedTime(started).TotalMilliseconds, 1);
            replay.StatusCode = (int)response.StatusCode;
            replay.ReasonPhrase = response.ReasonPhrase;
            replay.HttpVersion = $"HTTP/{response.Version}";
            var responseHeaders = response.Headers.Concat(response.Content.Headers)
                .SelectMany(h => h.Value.Select(v => new TrafficHeaderDto(h.Key, v)))
                .ToList();
            replay.ResponseHeaders = JsonSerializer.Serialize(responseHeaders, JsonSerializerOptions.Web);
            replay.ResponseContentType = response.Content.Headers.ContentType?.ToString();

            var capture = new BodyCapture(options.Value.MaxCapturedBodyLength);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                capture.Add(buffer.AsSpan(0, read));
            }

            replay.ResponseBody = capture.ToArray();
            replay.ResponseBodySize = capture.Total;
            replay.ResponseBodyTruncated = capture.Truncated;
            replay.BytesReceived = capture.Total;
            replay.State = TrafficStates.Done;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            replay.State = TrafficStates.Failed;
            replay.Error = ex.InnerException is { } inner ? $"{ex.Message} ({inner.Message})" : ex.Message;
        }

        replay.DurationMs = Math.Round(time.GetElapsedTime(started).TotalMilliseconds, 1);

        // Written now rather than queued, so the page can open it straight away.
        db.Sessions.Add(replay);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { id = replay.Id, statusCode = replay.StatusCode, errorMessage = replay.Error });
    }

    private static IResult Error(string message) =>
        Results.Json(new { errorMessage = message }, statusCode: StatusCodes.Status400BadRequest);

    private static IResult NotFound(string message = "We couldn't find that session. It may have been cleared or passed its retention.") =>
        Results.Json(new { errorMessage = message }, statusCode: StatusCodes.Status404NotFound);
}
