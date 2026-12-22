using DevEcho.Server.Processing.Processors;
using Scriban.Runtime;

namespace DevEcho.Server.Processing;

/// <summary>
/// Sample values for the names a step gives its own templates while it runs, such as job in an Async job's bodies or
/// message in a WebSocket reply. The template editor previews one setting without running its step, so without these
/// the names would read as empty.
/// </summary>
public static class TemplateSamples
{
    public sealed record Samples(IReadOnlyDictionary<string, object?> Globals, IReadOnlyDictionary<string, object?> Variables);

    private static readonly Dictionary<string, object?> Nothing = [];
    private static readonly Samples None = new(Nothing, Nothing);

    /// <param name="stepType">The step's type, e.g. async-job.</param>
    /// <param name="field">The setting's key, or rows key and column, e.g. "rules.reply".</param>
    /// <param name="context">The sample run, after the steps before this one.</param>
    public static Samples For(string? stepType, string? field, ProcessorContext context) => (stepType, field) switch
    {
        (AsyncJobProcessor.TypeName, "jobUrl") => Global("job", new ScriptObject { ["id"] = JobId }),
        (AsyncJobProcessor.TypeName, "acceptedBody" or "resultBody") => Global("job", new ScriptObject { ["id"] = JobId, ["url"] = $"/jobs/{JobId}" }),
        (AsyncJobProcessor.TypeName, "pendingBody") => Global("job", new ScriptObject
        {
            ["id"] = JobId, ["url"] = $"/jobs/{JobId}", ["polls"] = 1, ["progress"] = 50, ["created_at"] = context.Request.Timestamp.ToString("O"),
        }),
        (WebSocketProcessor.TypeName, "intervalMessage") => Global("tick", 1),
        (WebSocketProcessor.TypeName, "rules.reply") => Global("message", new ScriptObject
        {
            ["text"] = "{\"type\":\"hello\"}", ["json"] = new ScriptObject { ["type"] = "hello" },
        }),
        (ValidateRequestProcessor.TypeName, "failureBody") => Global("validation", new ScriptObject
        {
            ["valid"] = false, ["errors"] = new ScriptArray { "Sample problem: id is required" },
        }),
        (OAuthServerProcessor.TypeName, "claims.value") => Global("oauth", new ScriptObject
        {
            ["subject"] = "test-user", ["client_id"] = "my-app", ["scope"] = "openid profile", ["grant_type"] = "authorization_code",
        }),
        (RateLimitProcessor.TypeName, "body") => Variable("rate_limit", new ScriptObject
        {
            ["key"] = "sample", ["count"] = 11, ["limit"] = 10, ["remaining"] = 0, ["retry_after"] = 30,
        }),
        (ServerSentEventsProcessor.TypeName, "events.event" or "events.data" or "events.id") =>
            new Samples(Nothing, new Dictionary<string, object?> { ["event_number"] = 1, ["repeat_number"] = 1 }),
        (GrpcProcessor.TypeName, "response" or "statusMessage") => Variable("grpc", new ScriptObject
        {
            ["method"] = context.Request.Path.TrimStart('/'),
            ["request"] = context.Request.Json() ?? new ScriptObject(),
            ["metadata"] = ProcessorResults.Headers(context.Request.Headers),
        }),
        _ => None,
    };

    private const string JobId = "0198c0de-0000-7000-8000-000000000001";

    private static Samples Global(string name, object? value) => new(new Dictionary<string, object?> { [name] = value }, Nothing);

    private static Samples Variable(string name, object? value) => new(Nothing, new Dictionary<string, object?> { [name] = value });

    /// <summary>A gRPC call can't be typed by hand, so a JSON sample body stands in for the decoded message.</summary>
    private static object? Json(this Requests.RequestData request) => ScribanRenderer.ParseJson(request.Body) as ScriptObject;
}
