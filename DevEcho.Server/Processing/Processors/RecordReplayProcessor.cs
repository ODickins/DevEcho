using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Flows;

namespace DevEcho.Server.Processing.Processors;

public sealed class RecordReplaySettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Mode { get; set; } = "replay";
    public string MatchOn { get; set; } = "query";
    public string StoreName { get; set; } = "recordings";
    public string? DropHeaders { get; set; } = "Host, Cookie";
    public List<HeaderSetting> Headers { get; set; } = [];
    public int TimeoutMs { get; set; } = 30_000;
    public bool OnlyKeepSuccess { get; set; } = true;
}

/// <summary>Sends the first call for each request to the real API, saves the reply, and serves the saved reply every time after.</summary>
public sealed class RecordReplayProcessor(ScribanRenderer renderer, SecretProtector protector, IHttpClientFactory clients, TimeProvider time) : Processor<RecordReplaySettings>
{
    public const string TypeName = "record-replay";
    private const int MaxRecordedBytes = 5 * 1024 * 1024;

    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Trailer", "Upgrade", "Proxy-Authorization",
        "Proxy-Authenticate", "Proxy-Connection", "Content-Length",
    };

    public override string Type => TypeName;
    public override string Name => "Record and replay";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Calls the real API the first time, saves its reply, and serves the saved reply every time after.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("baseUrl", "Real API base URL", "", "The request's path and query are added to it, e.g. https://api.example.com.") with { Required = true },
        Field.Select("mode", "Mode", [
            "replay=Record once, then replay",
            "record=Always call the API and record again",
            "replayOnly=Only replay (never call the API)",
        ]),
        Field.Select("matchOn", "A recording matches on", ["path=Method and path", "query=Method, path and query", "body=Method, path, query and body"], value: "query"),
        Field.Text("storeName", "Keep recordings in store", "recordings",
            "A Stateful store kept with this flow. Open Current values below to see or clear them.") with { Required = true },
        Field.Text("dropHeaders", "Drop these headers", "Host, Cookie", "Comma separated; not sent to the real API. Hop-by-hop headers are always dropped."),
        Field.SentHeaders("headers", "Add or replace headers", "Sent on top of the caller's own, such as an API key the real service wants. Values are templates. A secret one is used as written and never shown again."),
        Field.Number("timeoutMs", "Timeout (ms)", 30_000, 100, 300_000),
        Field.Switch("onlyKeepSuccess", "Only keep successful replies", true, "On: 5xx replies and failed calls aren't recorded, so the next request tries again."),
    ];

    protected override string SecretDestination(RecordReplaySettings settings) => OutgoingSecrets.UrlDestination(settings.BaseUrl);

    protected override async Task ExecuteAsync(ProcessorContext context, RecordReplaySettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var storeName = string.IsNullOrWhiteSpace(settings.StoreName) ? "recordings" : settings.StoreName.Trim();
        var scope = context.Flow.Id.ToString();
        var key = RecordingKey(request, settings.MatchOn);

        if (settings.Mode != "record" && context.Store.Store.Read(scope, storeName, key) is { } saved)
        {
            Replay(context, saved);
            context.StepNote = $"Replayed the recording of {key} from {saved["recordedAt"]}";
            return;
        }

        if (settings.Mode == "replayOnly")
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.SetBody(new JsonObject { ["errorMessage"] = $"We have no recording of {key} yet." }.ToJsonString());
            context.StepNote = $"No recording of {key}";
            return;
        }

        var url = settings.BaseUrl.Trim().TrimEnd('/') + "/" + request.Path.TrimStart('/') + request.QueryString;
        if (context.FakeOutsideCalls)
        {
            context.Response.SetBody(string.Empty);
            context.StepNote = $"Faked {request.Method} {url} (no real request made, nothing recorded)";
            return;
        }

        var dropped = new HashSet<string>(
            (settings.DropHeaders ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        var headers = request.Headers
            .Where(h => !HopByHop.Contains(h.Key) && !dropped.Contains(h.Key) && !FlowPick.IsHeader(h.Key))
            .Select(h => new KeyValuePair<string, string>(h.Key, h.Value));

        // Ours come last, so they win over the caller's.
        var secrets = new OutgoingSecrets(protector, SecretDestination(settings));
        var added = secrets.Headers(settings.Headers, renderer, context);
        HttpRequestMessage message;
        try
        {
            message = OutboundHttp.Build(request.Method, url, headers.Concat(secrets.Fill(added)), request.BodyBytes.Length > 0 ? request.BodyBytes : null);
        }
        catch (ProcessorException ex)
        {
            ProcessorResults.StopWith502(context, Name, secrets.Clean(ex.Message));
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(settings.TimeoutMs, 100, 300_000)));
        HttpResponseMessage response;
        try
        {
            using (message)
            {
                response = await clients.CreateClient(OutboundHttp.ClientName).SendAsync(message, cts.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ProcessorResults.StopWith502(context, Name, $"No reply from {url} within {settings.TimeoutMs} ms");
            return;
        }
        catch (HttpRequestException ex)
        {
            ProcessorResults.StopWith502(context, Name, secrets.Clean(ex.Message));
            return;
        }

        using (response)
        {
            var body = secrets.CleanReply(await response.Content.ReadAsByteArrayAsync(cts.Token), response.Content.Headers.ContentType?.ToString());
            var status = (int)response.StatusCode;
            var replyHeaders = new JsonObject();
            foreach (var (name, value) in secrets.CleanReply(OutboundHttp.Headers(response)))
            {
                if (!HopByHop.Contains(name) && !name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    replyHeaders[name] = value;
                }
            }

            var recording = new JsonObject
            {
                ["status"] = status,
                ["contentType"] = response.Content.Headers.ContentType?.ToString(),
                ["headers"] = replyHeaders,
                ["body"] = Convert.ToBase64String(body),
                ["recordedAt"] = time.GetUtcNow().ToString("O"),
                ["url"] = url,
            };
            Replay(context, recording);

            var keep = !(settings.OnlyKeepSuccess && status >= 500) && body.Length <= MaxRecordedBytes;
            if (keep)
            {
                context.Store.Update(scope, storeName, key, data =>
                {
                    data.Clear();
                    foreach (var (name, value) in recording)
                    {
                        data[name] = value?.DeepClone();
                    }
                }, ttl: null, clearExpiry: true);
            }

            context.StepNote = $"{request.Method} {url} → {status}, " + (keep ? $"recorded as {key}" : "not recorded");
        }
    }

    private static void Replay(ProcessorContext context, JsonObject recording)
    {
        var response = context.Response;
        response.StatusCode = (int?)recording["status"] ?? 200;
        if (recording["headers"] is JsonObject headers)
        {
            foreach (var (name, value) in headers)
            {
                if (value is not null)
                {
                    response.Headers[name] = value.GetValue<string>();
                }
            }
        }

        var contentType = (string?)recording["contentType"];
        response.ContentType = contentType;
        var body = recording["body"] is { } b ? Convert.FromBase64String(b.GetValue<string>()) : [];
        response.SetBody(body, contentType);
    }

    /// <summary>
    /// "GET /orders?status=open" (with a short hash of the body when bodies count). Long keys are hashed so they stay readable
    /// in the store list.
    /// </summary>
    public static string RecordingKey(Requests.RequestData request, string matchOn)
    {
        var key = $"{request.Method} {request.Path}" + (matchOn is "query" or "body" ? request.QueryString : string.Empty);
        if (matchOn == "body" && request.BodyBytes.Length > 0)
        {
            key += " #" + Convert.ToHexString(SHA256.HashData(request.BodyBytes))[..12].ToLowerInvariant();
        }

        return key.Length <= 200 ? key : key[..120] + " #" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
    }
}
