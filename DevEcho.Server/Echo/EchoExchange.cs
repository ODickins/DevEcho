using System.Diagnostics;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Requests;

namespace DevEcho.Server.Echo;

/// <summary>A flow that may answer a request.</summary>
/// <param name="RequiredProcessor">Only branches with an enabled processor of this type may answer (CORS preflights).</param>
public sealed record EchoCandidate(CompiledFlow Flow, string? RequiredProcessor);

/// <summary>One request on its way through <see cref="EchoHandler"/>, and how it was answered.</summary>
public sealed class EchoExchange(HttpContext http, RequestData request, long started)
{
    public HttpContext Http => http;
    public RequestData Request => request;

    /// <summary>How many flows matched the method and path, whether or not one of their branches applied.</summary>
    public int PathMatches { get; set; }

    /// <summary>The flows the request could go to.</summary>
    public FlowPick? Pick { get; set; }

    /// <summary>
    /// Test and Debug: the flow that answers this request when it doesn't ask for one by id, when that is another than the one tested.
    /// </summary>
    public string? UsualFlowName { get; set; }

    /// <summary>The flow that answered; null when none did.</summary>
    public Flow? Flow { get; private set; }
    public FlowRunResult? Result { get; private set; }

    /// <summary>What went wrong outside a processor's own error handling.</summary>
    public Exception? Crash { get; set; }

    /// <summary>The response that was sent, once finished.</summary>
    public ResponseData? Response { get; set; }

    /// <summary>What went into history, once finished.</summary>
    public HistoryEntry? Entry { get; set; }

    /// <summary>The debugger's time spent in steps, so waiting for someone to press Step isn't counted.</summary>
    public TimeSpan? DebugTime { get; set; }

    public TimeSpan Elapsed => DebugTime ?? Stopwatch.GetElapsedTime(started);

    public void Answer(EchoCandidate candidate, FlowRunResult result)
    {
        Flow = candidate.Flow.Flow;
        // A preflight only asks what is allowed, so it never sets off callbacks or tags.
        Result = candidate.RequiredProcessor is null ? result : result with { Callbacks = [], Tags = null };
    }
}
