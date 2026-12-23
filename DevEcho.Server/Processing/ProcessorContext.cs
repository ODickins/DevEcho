using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;
using DevEcho.Server.Requests;
using DevEcho.Server.State;

namespace DevEcho.Server.Processing;

/// <summary>How the response should go wrong on purpose (set by Fault injection).</summary>
public enum ResponseFault
{
    None,

    /// <summary>Hold the connection open without answering.</summary>
    Hang,

    /// <summary>Close the connection without sending anything.</summary>
    Drop,

    /// <summary>Send the headers and half of the body, then close.</summary>
    Truncate,
}

/// <summary>The response being built. Processors read and change it in order.</summary>
public sealed class ResponseData
{
    public int StatusCode { get; set; } = StatusCodes.Status200OK;
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A text body. Ignored when <see cref="BodyBytes"/> is set.</summary>
    public string? Body { get; set; }

    /// <summary>A binary body (a file, or a proxied reply). Wins over <see cref="Body"/>.</summary>
    public byte[]? BodyBytes { get; set; }

    public string? ContentType { get; set; }

    public ResponseFault Fault { get; set; }

    /// <summary>For <see cref="ResponseFault.Hang"/>: close after this long instead of waiting for the caller (at most 5 minutes).</summary>
    public TimeSpan? HangFor { get; set; }

    /// <summary>
    /// When set, the body goes out in these pieces, each after its delay (Slow stream, Server-sent events).
    /// <see cref="Body"/> still holds the whole text, for templates, tests and history.
    /// </summary>
    public List<ResponseChunk>? Chunks { get; set; }

    /// <summary>After the last chunk, keep the connection open (with keep-alive comments) until the caller leaves.</summary>
    public bool HoldOpen { get; set; }

    /// <summary>Set-Cookie header values (Set cookie). Each goes out as its own header.</summary>
    public List<string> Cookies { get; } = [];

    /// <summary>Trailers sent after the body (gRPC status). Ignored where the connection can't carry trailers.</summary>
    public Dictionary<string, string> Trailers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When set and the caller asked to upgrade, the connection becomes a WebSocket run by this plan.</summary>
    public Echo.WebSocketPlan? WebSocket { get; set; }

    /// <summary>Sets a text body sent in timed pieces.</summary>
    public void SetStreamedBody(IReadOnlyList<ResponseChunk> chunks, bool holdOpen = false)
    {
        Chunks = [.. chunks];
        HoldOpen = holdOpen;
        Body = string.Concat(chunks.Select(c => c.Text));
        BodyBytes = null;
    }

    /// <summary>Sets a text body, clearing any binary body.</summary>
    public void SetBody(string? body)
    {
        Body = body;
        BodyBytes = null;
        Chunks = null;
        HoldOpen = false;
    }

    /// <summary>Sets a binary body. Text bodies are also kept as text so templates can read them.</summary>
    public void SetBody(byte[] bytes, string? contentType)
    {
        Chunks = null;
        HoldOpen = false;
        BodyBytes = bytes;
        Body = IsText(contentType) ? Encoding.UTF8.GetString(bytes) : null;
    }

    public byte[] GetBodyBytes() => BodyBytes ?? (Body is null ? [] : Encoding.UTF8.GetBytes(Body));

    /// <summary>The body as templates see it: text, or a note for binary bodies.</summary>
    public string? TextBody => Body ?? (BodyBytes is { Length: > 0 } bytes ? $"[{bytes.Length} bytes of {ContentType ?? "binary data"}]" : null);

    public static bool IsText(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal)
            || type.EndsWith("json", StringComparison.Ordinal)
            || type.EndsWith("xml", StringComparison.Ordinal)
            || type is "application/javascript" or "application/x-www-form-urlencoded" or "application/graphql";
    }
}

/// <summary>One piece of a streamed body: wait <see cref="Delay"/>, then send <see cref="Text"/>.</summary>
public sealed record ResponseChunk(TimeSpan Delay, string Text);

/// <summary>A snapshot of the response after one processor ran, so later processors can build on it.</summary>
public sealed record StepOutput(
    string Type,
    string Name,
    int StatusCode,
    IReadOnlyDictionary<string, string> Headers,
    string? ContentType,
    string? Body);

/// <summary>Why a branch is being run. Test and Debug do everything a live request does; only Preview holds back.</summary>
public enum RunMode
{
    Live,

    /// <summary>Sent from the Test dialog.</summary>
    Test,

    /// <summary>Stepped through in the debugger, where Breakpoint steps pause.</summary>
    Debug,

    /// <summary>
    /// The template helper working out what a template sees: outside calls are faked, store changes are never saved,
    /// delays are skipped and counters (Sequence, Rate limit) are read without moving on.
    /// </summary>
    Preview,
}

/// <summary>An HTTP call to make after the response has been sent (Callback later).</summary>
/// <param name="Secrets">Fills in the secrets the URL, headers and body have stand-ins for, as the call goes out.</param>
public sealed record ScheduledCallback(
    string Method,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    string? Body,
    TimeSpan Delay,
    int Retries,
    Calls.OutgoingSecrets Secrets);

/// <summary>What a Call flow step asks the runner to do next.</summary>
/// <param name="KeepStatus">Leave out the status code of the called flow's Response setup.</param>
public sealed record FlowCallRequest(Guid FlowId, bool KeepStatus);

/// <summary>Everything a processor can see and change while a branch runs.</summary>
public sealed class ProcessorContext
{
    private JsonNode? _requestJson;
    private bool _requestJsonParsed;

    public required RequestData Request { get; init; }

    /// <summary>The flow whose steps are running: while a Call flow step runs another flow, that one.</summary>
    public required Flow Flow { get; set; }

    /// <summary>The flow that gives the request its answer, whatever flows it calls. For what belongs to that answer, such as a kept copy of it.</summary>
    public Flow AnsweringFlow { get => field ?? Flow; init; }

    /// <summary>Application services (singletons; create scopes for scoped services).</summary>
    public required IServiceProvider Services { get; init; }

    public RunMode Mode { get; init; } = RunMode.Live;

    /// <summary>Stateful store changes made by this request; applied only if it succeeds.</summary>
    public required StoreTransaction Store { get; init; }

    /// <summary>When on (debugging), processors that call other systems pretend to instead.</summary>
    public bool FakeOutsideCalls { get; set; }

    /// <summary>The branch being run; null while conditions are still being evaluated.</summary>
    public FlowBranch? Branch { get; set; }

    public ResponseData Response { get; } = new();

    /// <summary>Outputs of the processors that already ran, in order. A called flow only sees its own.</summary>
    public List<StepOutput> Steps { get; set; } = [];

    /// <summary>Set by Call flow: the flow to run before the branch goes on.</summary>
    public FlowCallRequest? Call { get; set; }

    /// <summary>Output of the processor that ran just before the current one.</summary>
    public StepOutput? Previous => Steps.Count > 0 ? Steps[^1] : null;

    /// <summary>Free-form values processors can share with later processors (exposed to Scriban as <c>vars</c>).</summary>
    public Dictionary<string, object?> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Calls to make once the response has gone out.</summary>
    public List<ScheduledCallback> Callbacks { get; } = [];

    /// <summary>Set by a processor to skip the rest of the branch (e.g. a failed validation or a fault).</summary>
    public string? StopReason { get; private set; }

    public bool Stopped => StopReason is not null;

    /// <summary>Set by Freeze clock: what "now" is for the templates in the rest of the branch. Null uses the real clock.</summary>
    public DateTimeOffset? FrozenNow { get; set; }

    /// <summary>A short line about what the current processor did, shown in the trace.</summary>
    public string? StepNote { get; set; }

    /// <summary>Position of the running processor in its branch, from 0.</summary>
    public int StepIndex { get; set; }

    /// <summary>Set by Breakpoint: the debugger's Run to next pause stops after the current step.</summary>
    public bool PauseRequested { get; set; }

    /// <summary>State saved by the current step (Snapshot), kept with that step in History.</summary>
    public JsonObject? StepSnapshot { get; set; }

    /// <summary>What the current step found wrong without failing (Check response), kept with that step in History.</summary>
    public IReadOnlyList<string>? StepProblems { get; set; }

    /// <summary>Labels for the request's History entry (Tag request), in the order they were added, without repeats.</summary>
    public List<string> Tags { get; } = [];

    public void Stop(string reason) => StopReason = reason;

    /// <summary>
    /// Run once the branch has finished, with the final response and whether it failed (Idempotency key keeps the answer).
    /// Not run for template-helper previews.
    /// </summary>
    public List<Action<ResponseData, bool>> OnCompleted { get; } = [];

    private bool _requestXmlParsed;
    private System.Xml.Linq.XDocument? _requestXml;
    private Xml.SoapRequest? _requestSoap;

    /// <summary>The request body parsed as JSON, or null when it is not JSON.</summary>
    public JsonNode? RequestJson
    {
        get
        {
            if (!_requestJsonParsed)
            {
                _requestJsonParsed = true;
                try
                {
                    _requestJson = string.IsNullOrWhiteSpace(Request.Body) ? null : JsonNode.Parse(Request.Body);
                }
                catch (JsonException)
                {
                    _requestJson = null;
                }
            }

            return _requestJson;
        }
    }

    /// <summary>The request body parsed as XML, or null when it is not XML. Read without DTDs or external entities.</summary>
    public System.Xml.Linq.XDocument? RequestXml
    {
        get
        {
            if (!_requestXmlParsed)
            {
                _requestXmlParsed = true;
                _requestXml = Xml.XmlTools.TryParse(Request.Body, Request.ContentType);
            }

            return _requestXml;
        }
    }

    /// <summary>The SOAP envelope the request carries, or null when it isn't SOAP.</summary>
    public Xml.SoapRequest? RequestSoap => _requestSoap ??= Xml.SoapTools.Read(RequestXml, Request);

    public void RecordStep(string type, string name) => Steps.Add(new StepOutput(
        type,
        name,
        Response.StatusCode,
        new Dictionary<string, string>(Response.Headers, StringComparer.OrdinalIgnoreCase),
        Response.ContentType,
        Response.TextBody));
}

/// <summary>A failure a processor reports on purpose; the message is shown to the caller and in history.</summary>
public class ProcessorException(string message) : Exception(message);

/// <summary>
/// What happened in one processor step, kept in history. On success it carries the response as it
/// stood after the step, which is what the next step saw as <c>previous</c>.
/// </summary>
/// <param name="Problems">What the step found wrong with the response (Check response).</param>
/// <param name="Skipped">The step didn't run, because an earlier one answered; a later step that always runs did.</param>
/// <param name="Depth">0 for the flow that answered, 1 for the steps of a flow it called, and so on. A called flow's steps come right after the step that called it.</param>
/// <param name="CalledFlowId">For Call flow: the flow it ran.</param>
public sealed record StepLog(
    string Type,
    string Name,
    bool Success,
    double DurationMs,
    string? Error,
    int? StatusCode = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    string? ContentType = null,
    string? Body = null,
    string? Note = null,
    JsonObject? Snapshot = null,
    IReadOnlyList<string>? Problems = null,
    bool Skipped = false,
    int Depth = 0,
    Guid? CalledFlowId = null,
    string? CalledFlow = null);
