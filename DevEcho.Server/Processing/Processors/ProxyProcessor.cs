using System.Diagnostics;
using DevEcho.Server.Calls;
using DevEcho.Server.Flows;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Processing.Processors;

public sealed class ProxySettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string PathMode { get; set; } = "same";
    public string? Path { get; set; }
    public int TimeoutMs { get; set; } = 30_000;
    public string? DropHeaders { get; set; } = "Host, Cookie";
    public List<HeaderSetting> Headers { get; set; } = [];
    public bool UseUpstreamStatus { get; set; } = true;
    public bool RecordReplies { get; set; }
}

/// <summary>Forwards the request to a real service and sends back its reply.</summary>
public sealed class ProxyProcessor(ScribanRenderer renderer, SecretProtector protector, IHttpClientFactory clients, ProxyRecorder recorder) : Processor<ProxySettings>
{
    public const string TypeName = "proxy";

    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Trailer", "Upgrade", "Proxy-Authorization",
        "Proxy-Authenticate", "Proxy-Connection", "Content-Length",
    };

    public override string Type => TypeName;
    public override string Name => "Proxy to real upstream";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Forwards the request to a real service and sends back its reply.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("baseUrl", "Upstream base URL", "", "e.g. https://api.real-carrier.com") with { Required = true },
        Field.Select("pathMode", "Path", ["same=Same path as the request", "rewrite=Rewrite…"]),
        Field.ScribanLine("path", "Rewritten path", "{{ request.path }}", "Scriban. The query string is always passed on.", "pathMode=rewrite"),
        Field.Number("timeoutMs", "Timeout (ms)", 30_000, 1, 600000),
        Field.Text("dropHeaders", "Drop these headers", "Host, Cookie", "Comma separated. Hop-by-hop headers are always dropped."),
        Field.SentHeaders("headers", "Add or replace headers", "Sent on top of the caller's own, such as an API key the real service wants. Values are templates. A secret one is used as written and never shown again."),
        Field.Switch("useUpstreamStatus", "Use the upstream status and headers", true,
            "On: the upstream's status and headers win over Response setup. Off: only the body is used."),
        Field.Switch("recordReplies", "Record replies", false,
            "Saves each new reply as a switched-off draft branch you can review and keep: a quick way to build a mock from a real service."),
    ];

    /// <summary>
    /// Joins the base URL and path, and checks the result is still on the base URL's host and under its path
    /// ("../" in a rewritten path can't climb out of it).
    /// </summary>
    public static string UpstreamUrl(string baseUrl, string path, string queryString)
    {
        var root = baseUrl.Trim().TrimEnd('/');
        var url = root + "/" + path.TrimStart('/') + queryString;
        if (!Uri.TryCreate(root + "/", UriKind.Absolute, out var rootUri) || !Uri.TryCreate(url, UriKind.Absolute, out var full))
        {
            throw new ProcessorException($"{url} isn't a valid URL.");
        }

        if (!string.Equals(rootUri.GetLeftPart(UriPartial.Authority), full.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            || !full.AbsolutePath.StartsWith(rootUri.AbsolutePath, StringComparison.Ordinal))
        {
            throw new ProcessorException($"The path took the request outside {root}; we only proxy to paths under the upstream base URL.");
        }

        return full.AbsoluteUri;
    }

    protected override string SecretDestination(ProxySettings settings) => OutgoingSecrets.UrlDestination(settings.BaseUrl);

    protected override async Task ExecuteAsync(ProcessorContext context, ProxySettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        // The request path arrives decoded, so re-encode it: "%3F" must stay part of the path, not start a query.
        var path = settings.PathMode == "rewrite" && !string.IsNullOrWhiteSpace(settings.Path)
            ? renderer.Render(settings.Path, context).Trim()
            : new PathString("/" + request.Path.TrimStart('/')).ToUriComponent();
        var url = UpstreamUrl(settings.BaseUrl, path, request.QueryString);

        if (context.FakeOutsideCalls)
        {
            context.Response.SetBody(string.Empty);
            context.StepNote = $"Faked {request.Method} {url} (no real request made)";
            return;
        }

        var dropped = new HashSet<string>(
            (settings.DropHeaders ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        // When we're traced, the caller's trace context is swapped for ours (HttpClient adds it), so the upstream's
        // spans show up under this Proxy step in the same trace instead of skipping past DevEcho.
        var traced = Activity.Current is not null;
        var headers = request.Headers
            .Where(h => !HopByHop.Contains(h.Key) && !dropped.Contains(h.Key) && !FlowPick.IsHeader(h.Key))
            .Where(h => !traced || !DevEchoTelemetry.IsTraceContextHeader(h.Key))
            .Select(h => new KeyValuePair<string, string>(h.Key, h.Value));

        // Ours come last, so they win over the caller's.
        var secrets = new OutgoingSecrets(protector, SecretDestination(settings));
        var added = secrets.Headers(settings.Headers, renderer, context);
        using var message = OutboundHttp.Build(request.Method, url, headers.Concat(secrets.Fill(added)), request.BodyBytes.Length > 0 ? request.BodyBytes : null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(settings.TimeoutMs, 100, 300_000)));

        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(OutboundHttp.ClientName).SendAsync(message, cts.Token);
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
            var contentType = response.Content.Headers.ContentType?.ToString();
            var body = secrets.CleanReply(await response.Content.ReadAsByteArrayAsync(cts.Token), contentType);
            var status = (int)response.StatusCode;
            context.Response.SetBody(body, contentType);
            if (settings.UseUpstreamStatus)
            {
                context.Response.StatusCode = status;
                context.Response.ContentType = contentType;
                foreach (var (name, value) in secrets.CleanReply(OutboundHttp.Headers(response)))
                {
                    if (!HopByHop.Contains(name) && !name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.Headers[name] = value;
                    }
                }
            }
            else
            {
                context.Response.ContentType ??= contentType;
            }

            context.StepNote = $"{request.Method} {url} → {status}, {body.Length:N0} bytes";
            if (settings.RecordReplies && context.Mode != RunMode.Preview)
            {
                var recorded = await recorder.RecordAsync(context, status, contentType, body, cancellationToken);
                context.StepNote += recorded is null ? "" : $", {recorded}";
            }
        }
    }
}
