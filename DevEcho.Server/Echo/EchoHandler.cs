using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.History;
using DevEcho.Server.Processing;
using DevEcho.Server.Requests;
using DevEcho.Server.Telemetry;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Echo;

/// <summary>Handles every request outside the admin path: match a flow, run its processors, respond, record history.</summary>
public sealed class EchoHandler(
    FlowCache flowCache,
    FlowRunner runner,
    HistoryQueue history,
    CallbackService callbacks,
    IOptionsMonitor<DevEchoOptions> options,
    ILogger<EchoHandler> logger)
{
    private static readonly HashSet<string> RestrictedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Upgrade",
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public Task HandleAsync(HttpContext http) => RunAsync(http, null, RunMode.Live);

    /// <summary>
    /// Takes one request all the way: match, run, respond, record. Test uses it too, with a
    /// <see cref="SimulatedRequest"/> and the flow from the editor, which is then the only one that can answer.
    /// Returns null when there is nothing to record: the path is the admin's, or the caller went away.
    /// </summary>
    public async Task<EchoExchange?> RunAsync(HttpContext http, CompiledFlow? draft, RunMode mode)
    {
        var settings = options.CurrentValue;
        var cancellationToken = http.RequestAborted;

        if (http.Request.Path.StartsWithSegments(settings.NormalizedAdminPath))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return null;
        }

        var started = Stopwatch.GetTimestamp();
        var exchange = new EchoExchange(http, await RequestReader.ReadAsync(http, cancellationToken), started);
        try
        {
            var flows = await flowCache.LookupAsync(cancellationToken);
            await foreach (var candidate in CandidatesAsync(exchange, draft, flows, cancellationToken))
            {
                var result = await runner.RunAsync(candidate.Flow, exchange.Request, mode, settings.MaxCapturedBodyLength, cancellationToken,
                    candidate.RequiredProcessor, flows);
                if (result is not null)
                {
                    exchange.Answer(candidate, result);
                    break;
                }

                // Path matched but no branch applies: try the next flow.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null; // The caller went away; nothing to send.
        }
        catch (Exception ex)
        {
            // Anything that slips past the processors' own error handling: answer 500 and keep it in history.
            exchange.Crash = ex;
        }

        await FinishAsync(exchange);
        return exchange;
    }

    /// <summary>
    /// Starts a request for the debugger: like Test, stopped before the branch's first step.
    /// The run is null when the flow doesn't answer. Call <see cref="FinishAsync"/> once the run is finished, or straight away without one.
    /// </summary>
    public async Task<(EchoExchange Exchange, EchoCandidate? Candidate, BranchRun? Run)> StartDebugAsync(
        HttpContext http, CompiledFlow draft, CancellationToken cancellationToken)
    {
        var exchange = new EchoExchange(http, await RequestReader.ReadAsync(http, cancellationToken), Stopwatch.GetTimestamp());
        var flows = await flowCache.LookupAsync(cancellationToken);
        await foreach (var candidate in CandidatesAsync(exchange, draft, flows, cancellationToken))
        {
            if (runner.Start(candidate.Flow, exchange.Request, RunMode.Debug, requireProcessorType: candidate.RequiredProcessor, flows: flows) is { } run)
            {
                return (exchange, candidate, run);
            }
        }

        return (exchange, null, null);
    }

    /// <summary>The flows to try for a request, best first. Sets the request's route values for each one as it is handed out.</summary>
    private async IAsyncEnumerable<EchoCandidate> CandidatesAsync(
        EchoExchange exchange, CompiledFlow? draft, FlowLookup flows, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = exchange.Request;
        var path = exchange.Http.Request.Path;
        var pick = exchange.Pick = draft is null ? await flowCache.PickAsync(request.Headers, cancellationToken) : FlowPick.Draft(draft);
        if (draft?.Flow is { Enabled: true, Group: null or { Enabled: true } })
        {
            exchange.UsualFlowName = await UsualFlowNameAsync(request, path, draft, flows, cancellationToken);
        }

        var matches = FlowCache.Match(pick.Flows, request.Method, path);
        exchange.PathMatches = matches.Count;
        foreach (var match in matches)
        {
            request.Route = match.RouteValues;
            yield return new EchoCandidate(match.Flow, null);
        }

        // A browser's CORS preflight (OPTIONS) goes to the flows for the method it asks about,
        // but only to branches with a CORS processor, so nothing else runs for it.
        if (Processing.Processors.CorsProcessor.IsPreflight(request.Method, request.Headers))
        {
            var requested = request.Headers["access-control-request-method"].Trim().ToUpperInvariant();
            foreach (var match in FlowCache.Match(pick.Flows, requested, path))
            {
                request.Route = match.RouteValues;
                yield return new EchoCandidate(match.Flow, Processing.Processors.CorsProcessor.TypeName);
            }
        }
    }

    /// <summary>
    /// The flow that would answer a tested request if nothing asked for the tested one, or null when that is the tested one
    /// (or none). Looks at branch conditions but runs nothing.
    /// </summary>
    private async Task<string?> UsualFlowNameAsync(RequestData request, PathString path, CompiledFlow draft, FlowLookup flows, CancellationToken cancellationToken)
    {
        foreach (var match in await flowCache.MatchWithAsync(draft, request.Method, path, cancellationToken))
        {
            request.Route = match.RouteValues;
            if (runner.Start(match.Flow, request, RunMode.Preview, flows: flows) is not null)
            {
                return match.Flow == draft ? null : match.Flow.Flow.Name;
            }
        }

        return null;
    }

    /// <summary>Sends the response, schedules callbacks and records the exchange in history.</summary>
    public async Task FinishAsync(EchoExchange exchange)
    {
        var settings = options.CurrentValue;
        var http = exchange.Http;
        var cancellationToken = http.RequestAborted;
        var request = exchange.Request;
        var result = exchange.Result;
        var matchedFlow = exchange.Flow;
        var matchedBranch = result?.Branch;
        var error = result?.Error;
        var crash = exchange.Crash;
        var response = crash is null ? result?.Response : Crashed(matchedFlow, crash, "while running the flow");

        if (response is null)
        {
            request.Route = new Dictionary<string, string?>();
            response = FlowRunner.NotMatchedResponse(request, exchange.PathMatches, settings.NormalizedAdminPath, exchange.Pick);
        }

        if (!settings.DiagnosticHeaders)
        {
            response.Headers.Remove("X-DevEcho-Error");
            response.Headers.Remove("X-DevEcho-Unmatched");
            response.Headers.Remove(Processing.Processors.CheckResponseProcessor.MismatchHeader);
        }

        if (matchedFlow is not null && settings.DiagnosticHeaders)
        {
            response.Headers["X-DevEcho-Flow"] = AsciiHeaderValue(matchedFlow.Name);
            if (matchedBranch is not null)
            {
                response.Headers["X-DevEcho-Branch"] = AsciiHeaderValue(matchedBranch.Name);
            }
        }

        try
        {
            await WriteResponseAsync(http, response, settings.SandboxMockPages, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            crash ??= ex;
            logger.LogError(ex, "Writing the response for {Method} {Path} failed", request.Method, request.Path);
            if (!http.Response.HasStarted)
            {
                // Nothing reached the caller yet, so send a plain 500 that says what went wrong instead.
                response = Crashed(matchedFlow, ex, "while sending the response");
                http.Response.Clear();
                try
                {
                    await WriteResponseAsync(http, response, settings.SandboxMockPages, cancellationToken);
                }
                catch (Exception)
                {
                    http.Abort();
                }
            }
            else
            {
                http.Abort();
            }
        }

        var duration = exchange.Elapsed;
        if (crash is not null)
        {
            error = $"{(error is null ? "" : error + "\n")}Crashed: {crash.Message}\n\n{crash}";
        }

        // The request's server span (ASP.NET Core's): say which flow and branch answered, so traces can be searched by flow.
        if (Activity.Current is { } server)
        {
            server.SetTag(DevEchoTelemetry.RequestId, request.Id);
            server.SetTag(DevEchoTelemetry.Matched, matchedFlow is not null);
            if (matchedFlow is not null)
            {
                server.SetTag(DevEchoTelemetry.FlowId, matchedFlow.Id.ToString());
                server.SetTag(DevEchoTelemetry.FlowName, matchedFlow.Name);
                server.SetTag(DevEchoTelemetry.FlowPath, matchedFlow.PathTemplate);
                server.SetTag(DevEchoTelemetry.BranchName, matchedBranch?.Name);
            }

            if (crash is not null)
            {
                server.Fail(crash);
            }
        }

        foreach (var callback in result?.Callbacks ?? [])
        {
            callbacks.Schedule(callback, request.Id, matchedFlow);
        }

        var max = settings.MaxCapturedBodyLength;
        var responseBytes = response.GetBodyBytes();
        var responseHeaders = new Dictionary<string, string>(response.Headers, StringComparer.OrdinalIgnoreCase);
        if (response.ContentType is not null)
        {
            responseHeaders["Content-Type"] = response.ContentType;
        }

        ResponseExtras.AddToHistoryHeaders(responseHeaders, response);

        exchange.Entry = new HistoryEntry
        {
            Timestamp = request.Timestamp,
            FlowId = matchedFlow?.Id,
            FlowName = matchedFlow?.Name,
            BranchName = matchedBranch?.Name,
            Method = request.Method,
            Path = request.Path,
            QueryString = string.IsNullOrEmpty(request.QueryString) ? null : request.QueryString,
            RemoteIp = request.RemoteIp,
            RequestHeaders = JsonSerializer.Serialize(request.Headers),
            RequestBodyData = Capture(request.BodyBytes, max),
            RequestBodySize = request.BodyBytes.Length,
            RequestContentType = request.ContentType,
            RequestBodyTruncated = max > 0 && request.BodyBytes.Length > max,
            StatusCode = response.StatusCode,
            ResponseHeaders = JsonSerializer.Serialize(responseHeaders),
            ResponseBodyData = Capture(responseBytes, max),
            ResponseBodySize = responseBytes.Length,
            ResponseContentType = response.ContentType,
            ResponseBodyTruncated = max > 0 && responseBytes.Length > max,
            DurationMs = Math.Round(duration.TotalMilliseconds, 2),
            Error = error,
            Tags = result?.Tags?.Select(t => new HistoryTag { Tag = t }).ToList() ?? [],
            Steps = JsonSerializer.Serialize(result?.Steps ?? [], JsonOptions),
            Kind = HistoryKinds.Request,
            RequestId = request.Id,
        };
        exchange.Response = response;
        history.Enqueue(exchange.Entry);
    }

    /// <summary>The answer when something failed outside a processor: 500 with the same shape as a processor error.</summary>
    private static ResponseData Crashed(Flow? flow, Exception ex, string when)
    {
        var response = FlowRunner.ErrorResponse(flow ?? new Flow { Name = "(none)" }, "(none)", $"Something went wrong {when}: {ex.Message}");
        response.Headers.Remove("X-DevEcho-Error");
        response.Headers["X-DevEcho-Error"] = $"Something went wrong {when}";
        return response;
    }

    /// <summary>Kinds of response a browser would run as a page, with script, on this origin.</summary>
    private static readonly string[] PageTypes =
    [
        "text/html", "application/xhtml+xml", "image/svg+xml", "text/xml", "application/xml", "text/xsl", "application/xslt+xml",
    ];

    /// <summary>
    /// Mock pages share an origin with the admin UI, so a mocked page echoing request data could otherwise act as the
    /// admin. The sandbox gives the page an origin of its own; scripts, forms and pop-ups still work.
    /// </summary>
    public const string MockPageSandbox =
        "sandbox allow-scripts allow-forms allow-popups allow-popups-to-escape-sandbox allow-modals allow-downloads";

    public static bool IsPageType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';')[0].Trim();
        return PageTypes.Any(t => mediaType.Equals(t, StringComparison.OrdinalIgnoreCase))
            || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WriteResponseAsync(HttpContext http, ResponseData response, bool sandboxPages, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = response.StatusCode;
        var allowsBody = AllowsBody(response.StatusCode);
        foreach (var (name, value) in response.Headers)
        {
            if (!RestrictedHeaders.Contains(name) && (allowsBody || !name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                http.Response.Headers[name] = AsciiHeaderValue(value);
            }
        }

        if (!string.IsNullOrEmpty(response.ContentType) && allowsBody)
        {
            http.Response.ContentType = response.ContentType;
        }

        if (sandboxPages && allowsBody && !http.Response.Headers.ContainsKey("Content-Security-Policy")
            && IsPageType(http.Response.ContentType))
        {
            http.Response.Headers["Content-Security-Policy"] = MockPageSandbox;
        }

        ResponseExtras.WriteCookies(http, response);
        if (response.WebSocket is { } plan && http.WebSockets.IsWebSocketRequest)
        {
            await WebSocketSession.RunAsync(http, response, plan, cancellationToken);
            return;
        }

        try
        {
            switch (response.Fault)
            {
                case ResponseFault.Drop:
                    http.Abort();
                    return;
                case ResponseFault.Hang:
                    // Hold the connection until the caller gives up (or 5 minutes pass), then drop it.
                    // Nobody is waiting on a simulated connection, so there "until the caller gives up" is over at once.
                    await Task.Delay(response.HangFor ?? (SimulatedRequest.Is(http) ? TimeSpan.Zero : TimeSpan.FromMinutes(5)), cancellationToken);
                    http.Abort();
                    return;
            }

            var body = response.GetBodyBytes();
            if (body.Length == 0 || HttpMethods.IsHead(http.Request.Method) || !AllowsBody(response.StatusCode))
            {
                return;
            }

            if (response.Fault == ResponseFault.Truncate)
            {
                // Promise the whole body, send half, then close: the caller sees a cut-off response.
                http.Response.ContentLength = body.Length;
                await http.Response.Body.WriteAsync(body.AsMemory(0, Math.Max(1, body.Length / 2)), cancellationToken);
                await http.Response.Body.FlushAsync(cancellationToken);
                http.Abort();
                return;
            }

            if (response.Chunks is { } chunks)
            {
                await WriteChunksAsync(http, chunks, response.HoldOpen, cancellationToken);
                return;
            }

            http.Response.ContentLength = body.Length;
            await http.Response.Body.WriteAsync(body, cancellationToken);
            ResponseExtras.WriteTrailers(http, response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller disconnected.
        }
    }

    /// <summary>1xx, 204 and 304 answers can't carry a body or Content-Length; the server refuses to send one.</summary>
    private static bool AllowsBody(int statusCode) => statusCode is >= 200 and not 204 and not 304;

    /// <summary>Longest a held-open stream (Server-sent events) stays open after its last event.</summary>
    private static readonly TimeSpan MaxHoldOpen = TimeSpan.FromMinutes(10);

    private static async Task WriteChunksAsync(HttpContext http, IReadOnlyList<ResponseChunk> chunks, bool holdOpen, CancellationToken cancellationToken)
    {
        // No Content-Length: the body goes out chunked, and each piece is flushed so the caller sees it arrive.
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.StartAsync(cancellationToken);
        foreach (var chunk in chunks)
        {
            if (chunk.Delay > TimeSpan.Zero)
            {
                await Task.Delay(chunk.Delay, cancellationToken);
            }

            await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(chunk.Text), cancellationToken);
            await http.Response.Body.FlushAsync(cancellationToken);
        }

        if (!holdOpen || SimulatedRequest.Is(http))
        {
            return;
        }

        // Keep an event stream open the way a real server would, with a comment every 15 seconds.
        var until = DateTime.UtcNow + MaxHoldOpen;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
            await http.Response.Body.WriteAsync(": keep-alive\n\n"u8.ToArray(), cancellationToken);
            await http.Response.Body.FlushAsync(cancellationToken);
        }
    }

    private static string AsciiHeaderValue(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        return builder.ToString();
    }

    private static byte[]? Capture(byte[] bytes, int maxLength) =>
        bytes.Length == 0 ? null : maxLength > 0 && bytes.Length > maxLength ? bytes[..maxLength] : bytes;
}
