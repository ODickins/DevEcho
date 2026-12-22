using System.Collections.Concurrent;
using System.Globalization;

namespace DevEcho.Server.Processing.Processors;

public sealed class FaultInjectionSettings
{
    public int HangSeconds { get; set; }

    public string When { get; set; } = "random";
    public double Chance { get; set; } = 10;
    public int EveryN { get; set; } = 5;
    public string Fault { get; set; } = "error";
    public int Status { get; set; } = 503;
    public string? Body { get; set; }
    public string? RetryAfter { get; set; }
}

/// <summary>Breaks some requests on purpose, so callers can test retries and timeouts.</summary>
public sealed class FaultInjectionProcessor(ScribanRenderer renderer) : Processor<FaultInjectionSettings>, IResettableStep
{
    public const string TypeName = "fault-injection";
    private readonly ConcurrentDictionary<string, long> _counters = new();

    public override string Type => TypeName;
    public override string Name => "Fault injection";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Fails a share of requests: an error, a hang, a dropped connection or a cut-off body.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("when", "When", ["random=Random %", "nth=Every Nth request", "always=Always"]),
        Field.Number("chance", "Chance (%)", 10, 0, 100, visibleWhen: "when=random"),
        Field.Number("everyN", "Every Nth request", 5, 1, 1000000, visibleWhen: "when=nth"),
        Field.Select("fault", "What goes wrong", [
            "error=Return an error",
            "hang=Hang: hold the connection until the client gives up",
            "drop=Drop the connection: close it with no response",
            "truncate=Cut the body short: send half the body, then close",
        ], "When the fault fires, the rest of the branch is skipped (except for Cut the body short, which needs the body)."),
        Field.Select("status", "Status", [
            "503=503 Service Unavailable", "500=500 Internal Server Error", "502=502 Bad Gateway",
            "504=504 Gateway Timeout", "429=429 Too Many Requests",
        ], visibleWhen: "fault=error"),
        Field.Number("hangSeconds", "Then close after (seconds)", 0, 0, 300,
            "0 holds the connection until the caller gives up (at most 5 minutes). Otherwise we close it with no answer after this long.", "fault=hang"),
        Field.Template("body", "Body", "{ \"error\": \"Injected fault\" }", visibleWhen: "fault=error"),
        Field.Text("retryAfter", "Retry-After header", "", "Seconds. Empty sends no header.", visibleWhen: "fault=error"),
    ];

    /// <summary>"Every Nth request" counts from one again.</summary>
    public void Reset() => _counters.Clear();

    protected override Task ExecuteAsync(ProcessorContext context, FaultInjectionSettings settings, CancellationToken cancellationToken)
    {
        var (fires, why) = settings.When switch
        {
            "always" => (true, "always"),
            "nth" => Nth(context, settings),
            _ => (Random.Shared.NextDouble() * 100 < Math.Clamp(settings.Chance, 0, 100), $"{settings.Chance.ToString(CultureInfo.InvariantCulture)}% chance"),
        };

        if (!fires)
        {
            context.StepNote = $"Fault did not fire ({why})";
            return Task.CompletedTask;
        }

        var reason = $"Fault fired ({why})";
        switch (settings.Fault)
        {
            case "hang":
                context.Response.Fault = ResponseFault.Hang;
                context.Response.HangFor = settings.HangSeconds > 0 ? TimeSpan.FromSeconds(Math.Min(settings.HangSeconds, 300)) : null;
                context.Stop(reason + (settings.HangSeconds > 0 ? $": hang, then close after {settings.HangSeconds} s" : ": hang"));
                break;
            case "drop":
                context.Response.Fault = ResponseFault.Drop;
                context.Stop(reason + ": drop the connection");
                break;
            case "truncate":
                context.Response.Fault = ResponseFault.Truncate;
                context.StepNote = reason + ": the body will be cut short";
                break;
            default:
                context.Response.StatusCode = settings.Status is >= 100 and <= 599 ? settings.Status : 503;
                if (!string.IsNullOrEmpty(settings.Body))
                {
                    var body = renderer.Render(settings.Body, context);
                    context.Response.SetBody(body);
                    var trimmed = body.TrimStart();
                    context.Response.ContentType = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? "application/json" : "text/plain; charset=utf-8";
                }

                if (!string.IsNullOrWhiteSpace(settings.RetryAfter))
                {
                    context.Response.Headers["Retry-After"] = settings.RetryAfter.Trim();
                }

                context.Stop($"{reason}: {context.Response.StatusCode}");
                break;
        }

        return Task.CompletedTask;
    }

    private (bool, string) Nth(ProcessorContext context, FaultInjectionSettings settings)
    {
        var n = Math.Max(1, settings.EveryN);
        var key = $"{context.Flow.Id}/{context.Branch?.Order}/{context.StepIndex}";
        var count = _counters.AddOrUpdate(key, 1, (_, c) => c + 1);
        return (count % n == 0, $"request {count}, every {n}");
    }
}
