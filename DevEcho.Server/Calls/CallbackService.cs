using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using DevEcho.Server.Data;
using DevEcho.Server.History;
using DevEcho.Server.Processing;
using DevEcho.Server.Telemetry;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Calls;

/// <summary>
/// Makes the calls that Callback later processors schedule, after the response has gone out.
/// Each attempt's final outcome is kept in History as a "callback" entry linked to the request that caused it.
/// </summary>
public sealed class CallbackService(
    IHttpClientFactory clients,
    HistoryQueue history,
    IOptionsMonitor<DevEchoOptions> options,
    IHostApplicationLifetime lifetime,
    ILogger<CallbackService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Most callbacks waiting or running at once. Past this, new ones are dropped (and say so in History).</summary>
    public const int MaxPending = 1000;

    private int _pending;

    public int Pending => Volatile.Read(ref _pending);

    public void Schedule(ScheduledCallback callback, string parentRequestId, Flow? flow)
    {
        if (Interlocked.Increment(ref _pending) > MaxPending)
        {
            Interlocked.Decrement(ref _pending);
            logger.LogWarning("Dropped a callback to {Url}: {Max} callbacks are already waiting", callback.Secrets.Mask(callback.Url), MaxPending);
            RecordDropped(callback, parentRequestId, flow);
            return;
        }

        // The callback goes out after the response, maybe minutes later: its own trace, linked to the request's.
        var cause = Activity.Current?.Context ?? default;
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(callback, parentRequestId, flow, cause, lifetime.ApplicationStopping);
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    private async Task RunAsync(ScheduledCallback callback, string parentRequestId, Flow? flow, ActivityContext cause, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(callback.Delay, stopping);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var activity = DevEchoTelemetry.StartRoot($"callback {callback.Method.ToUpperInvariant()}", linkTo: cause);
        activity?.SetTag(DevEchoTelemetry.RequestId, parentRequestId);
        activity?.SetTag(DevEchoTelemetry.FlowId, flow?.Id.ToString());
        activity?.SetTag(DevEchoTelemetry.FlowName, flow?.Name);

        // What we keep and show has dots for secrets; only the request itself gets the real ones.
        var secrets = callback.Secrets;
        var shownUrl = secrets.Mask(callback.Url);
        var bodyBytes = OutboundHttp.Utf8(callback.Body is null ? null : secrets.Mask(callback.Body));
        var max = options.CurrentValue.MaxCapturedBodyLength;
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        int status = 0;
        Dictionary<string, string> requestHeaders = [];
        Dictionary<string, string> responseHeaders = [];
        byte[] responseBody = [];
        string? responseType = null;
        string? error = null;

        while (true)
        {
            attempts++;
            error = null;
            try
            {
                using var message = OutboundHttp.Build(callback.Method, callback.Url, callback.Headers, callback.Body, secrets);
                requestHeaders = OutboundHttp.Headers(message);
                foreach (var (name, value) in callback.Headers.Where(h => secrets.In(h.Value)))
                {
                    requestHeaders[name] = secrets.Mask(value);
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await OutboundHttp.Client(clients, secretUrl: secrets.In(callback.Url)).SendAsync(message, timeout.Token);
                status = (int)response.StatusCode;
                responseHeaders = secrets.CleanReply(OutboundHttp.Headers(response));
                responseType = response.Content.Headers.ContentType?.ToString();
                responseBody = secrets.CleanReply(await response.Content.ReadAsByteArrayAsync(timeout.Token), responseType);
                if (status < 500)
                {
                    break;
                }

                error = $"Got {status}";
            }
            catch (Exception ex) when (!stopping.IsCancellationRequested)
            {
                error = secrets.Clean(ex is ProcessorException or BlockedDestinationException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
                if (ex is BlockedDestinationException || ex.InnerException is BlockedDestinationException)
                {
                    break; // trying again won't change where the URL points
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (attempts > callback.Retries)
            {
                break;
            }

            try
            {
                // Back off: 1 s, 2 s, 4 s, ...
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempts - 1)), stopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        stopwatch.Stop();
        activity?.SetTag(DevEchoTelemetry.Attempts, attempts);
        activity?.SetTag("http.response.status_code", status == 0 ? null : status);
        if (error is not null)
        {
            activity.Fail(error);
            logger.LogInformation("Callback {Method} {Url} failed after {Attempts} attempt(s): {Error}", callback.Method, shownUrl, attempts, error);
        }

        var uri = Uri.TryCreate(callback.Url, UriKind.Absolute, out var parsed) ? parsed : null;
        history.Enqueue(new HistoryEntry
        {
            Timestamp = DateTime.UtcNow,
            Kind = HistoryKinds.Callback,
            ParentRequestId = parentRequestId,
            RequestId = Guid.CreateVersion7().ToString("N"),
            FlowId = flow?.Id,
            FlowName = flow?.Name,
            BranchName = attempts > 1 ? $"{attempts} attempts" : null,
            Method = callback.Method.ToUpperInvariant(),
            Path = callback.Secrets.Mask(uri is null ? callback.Url : uri.GetLeftPart(UriPartial.Path)),
            QueryString = string.IsNullOrEmpty(uri?.Query) ? null : callback.Secrets.Mask(uri.Query),
            RemoteIp = null,
            RequestHeaders = JsonSerializer.Serialize(requestHeaders, JsonOptions),
            RequestBodyData = Capture(bodyBytes ?? [], max),
            RequestBodySize = bodyBytes?.Length ?? 0,
            RequestContentType = requestHeaders.GetValueOrDefault("Content-Type"),
            RequestBodyTruncated = max > 0 && (bodyBytes?.Length ?? 0) > max,
            StatusCode = status,
            ResponseHeaders = JsonSerializer.Serialize(responseHeaders, JsonOptions),
            ResponseBodyData = Capture(responseBody, max),
            ResponseBodySize = responseBody.Length,
            ResponseContentType = responseType,
            ResponseBodyTruncated = max > 0 && responseBody.Length > max,
            DurationMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2),
            Error = error,
            Steps = "[]",
        });
    }

    private void RecordDropped(ScheduledCallback callback, string parentRequestId, Flow? flow)
    {
        var uri = Uri.TryCreate(callback.Url, UriKind.Absolute, out var parsed) ? parsed : null;
        history.Enqueue(new HistoryEntry
        {
            Timestamp = DateTime.UtcNow,
            Kind = HistoryKinds.Callback,
            ParentRequestId = parentRequestId,
            RequestId = Guid.CreateVersion7().ToString("N"),
            FlowId = flow?.Id,
            FlowName = flow?.Name,
            Method = callback.Method.ToUpperInvariant(),
            Path = callback.Secrets.Mask(uri is null ? callback.Url : uri.GetLeftPart(UriPartial.Path)),
            QueryString = string.IsNullOrEmpty(uri?.Query) ? null : callback.Secrets.Mask(uri.Query),
            RequestHeaders = "{}",
            ResponseHeaders = "{}",
            Error = $"Not sent: {MaxPending} callbacks were already waiting.",
            Steps = "[]",
        });
    }

    private static byte[]? Capture(byte[] bytes, int maxLength) =>
        bytes.Length == 0 ? null : maxLength > 0 && bytes.Length > maxLength ? bytes[..maxLength] : bytes;
}
