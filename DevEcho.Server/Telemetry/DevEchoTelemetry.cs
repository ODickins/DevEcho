using System.Diagnostics;

namespace DevEcho.Server.Telemetry;

/// <summary>
/// DevEcho's own trace spans, on top of the ones ASP.NET Core, HttpClient, EF Core and MailKit already make.
/// <para>
/// We only use System.Diagnostics (no OpenTelemetry packages), so nothing is collected or sent unless something listens:
/// OpenTelemetry .NET auto-instrumentation (the OpenTelemetry Operator injects it into the pod), or an SDK in a host.
/// The image sets OTEL_DOTNET_AUTO_TRACES_ADDITIONAL_SOURCES to <see cref="SourceName"/> and MailKit's source,
/// so auto-instrumentation exports these spans without extra settings.
/// </para>
/// </summary>
public static class DevEchoTelemetry
{
    /// <summary>The ActivitySource name to subscribe to.</summary>
    public const string SourceName = "DevEcho";

    /// <summary>MailKit's own source for the Send email step's SMTP calls.</summary>
    public const string MailKitSourceName = "MailKit.Net.SmtpClient";

    public static readonly ActivitySource Source = new(SourceName, typeof(DevEchoTelemetry).Assembly.GetName().Version?.ToString());

    // Attribute names. DevEcho's own live under "devecho."; the rest are OpenTelemetry semantic conventions.
    public const string FlowId = "devecho.flow.id";
    public const string FlowName = "devecho.flow.name";
    public const string FlowPath = "devecho.flow.path";
    public const string BranchName = "devecho.branch.name";
    public const string BranchIndex = "devecho.branch.index";
    public const string Matched = "devecho.flow.matched";
    public const string RunMode = "devecho.run.mode";
    public const string RequestId = "devecho.request.id";
    public const string StepType = "devecho.step.type";
    public const string StepName = "devecho.step.name";
    public const string StepIndex = "devecho.step.index";
    public const string StepNote = "devecho.step.note";
    public const string CalledFlow = "devecho.step.called_flow";
    public const string StoreOutcome = "devecho.store.outcome";
    public const string BatchSize = "devecho.batch.size";
    public const string Attempts = "devecho.callback.attempts";
    public const string Deleted = "devecho.deleted.count";
    public const string TrafficSessionId = "devecho.traffic.session.id";
    public const string TrafficRecorded = "devecho.traffic.recorded";
    public const string TrafficDecrypted = "devecho.traffic.decrypted";

    /// <summary>
    /// Starts a span for work that isn't part of a request (background writers, cleanups, scheduled callbacks):
    /// a new trace, optionally linked to the request that caused it, instead of a child of whatever ran before.
    /// </summary>
    public static Activity? StartRoot(string name, ActivityKind kind = ActivityKind.Internal, ActivityContext linkTo = default)
    {
        if (!Source.HasListeners())
        {
            return null;
        }

        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            return Source.StartActivity(
                name, kind, parentContext: default, tags: null,
                links: linkTo == default ? null : [new ActivityLink(linkTo)]);
        }
        finally
        {
            // StartActivity makes the new span current; with no span, put back what was there.
            Activity.Current ??= previous;
        }
    }

    /// <summary>
    /// Starts a span whose parent comes from W3C trace context headers (traceparent / tracestate), as an app sending a call
    /// through the debugging proxy has. With no such headers it starts a new trace.
    /// </summary>
    public static Activity? StartFromHeaders(string name, ActivityKind kind, Func<string, string?> header)
    {
        if (!Source.HasListeners())
        {
            return null;
        }

        var parent = default(ActivityContext);
        DistributedContextPropagator.Current.ExtractTraceIdAndState(
            header,
            static (carrier, field, out value, out values) =>
            {
                values = null;
                value = ((Func<string, string?>)carrier!)(field);
            },
            out var traceParent,
            out var traceState);
        if (traceParent is not null)
        {
            ActivityContext.TryParse(traceParent, traceState, isRemote: true, out parent);
        }

        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            return Source.StartActivity(name, kind, parent);
        }
        finally
        {
            Activity.Current ??= previous;
        }
    }

    /// <summary>Marks the span as failed with a short description, the way OpenTelemetry exporters read it.</summary>
    public static Activity? Fail(this Activity? activity, string? description)
    {
        activity?.SetStatus(ActivityStatusCode.Error, description);
        return activity;
    }

    /// <summary>Marks the span as failed and records the exception as a span event.</summary>
    public static Activity? Fail(this Activity? activity, Exception exception)
    {
        if (activity is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            activity.AddException(exception);
        }

        return activity;
    }

    /// <summary>
    /// Leaves the current request out of traces (health probes run every few seconds and would bury everything else).
    /// Children started after this follow the parent's decision, so their database spans are dropped too.
    /// </summary>
    public static void DontRecord(Activity? activity)
    {
        if (activity is null)
        {
            return;
        }

        activity.IsAllDataRequested = false;
        activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
    }

    /// <summary>Header names that carry trace context between services.</summary>
    public static bool IsTraceContextHeader(string name) =>
        name.Equals("traceparent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("tracestate", StringComparison.OrdinalIgnoreCase)
        || name.Equals("baggage", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Request-Id", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Correlation-Context", StringComparison.OrdinalIgnoreCase);
}
