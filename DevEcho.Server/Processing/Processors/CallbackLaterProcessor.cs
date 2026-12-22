namespace DevEcho.Server.Processing.Processors;

public sealed class CallbackLaterSettings
{
    public string Method { get; set; } = "POST";
    public string Url { get; set; } = string.Empty;
    public List<HeaderSetting> Headers { get; set; } = [];
    public string? Body { get; set; }
    public int DelayMs { get; set; } = 5000;
    public double RandomMarginPercent { get; set; }
    public int Retries { get; set; }
}

/// <summary>Calls another system after the response has gone out, such as a delivery receipt.</summary>
public sealed class CallbackLaterProcessor(ScribanRenderer renderer) : Processor<CallbackLaterSettings>
{
    public const string TypeName = "callback-later";

    public override string Type => TypeName;
    public override string Name => "Callback later";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Calls another system after the response has gone out. Never holds up the response.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("method", "Method", [.. Field.HttpMethods], value: "POST"),
        Field.ScribanLine("url", "URL", "{{ request.json.callbackUrl }}", "Scriban allowed.") with { Required = true },
        Field.Headers("headers", "Headers", "Values are templates.", ("Content-Type", "application/json")),
        Field.Template("body", "Body", "{\n  \"status\": \"delivered\"\n}",
            "Rendered when this step runs, so it can use vars from earlier steps."),
        Field.Number("delayMs", "Send after (ms)", 5000, 0, 3600000),
        Field.Number("randomMarginPercent", "Random margin ± %", 0, 0, 100),
        Field.Select("retries", "Retries if it fails", ["0=None", "3=3 times, backing off", "5=5 times, backing off"]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, CallbackLaterSettings settings, CancellationToken cancellationToken)
    {
        var method = string.IsNullOrWhiteSpace(settings.Method) ? "POST" : settings.Method.Trim().ToUpperInvariant();
        var url = renderer.Render(settings.Url, context).Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ProcessorException($"Callback URL '{url}' is not an absolute http(s) URL.");
        }

        var headers = settings.Headers
            .Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .ToDictionary(h => h.Name.Trim(), h => renderer.Render(h.Value, context), StringComparer.OrdinalIgnoreCase);
        var body = settings.Body is null ? null : renderer.Render(settings.Body, context);
        var delay = DelayProcessor.ComputeDelay(new DelaySettings { Milliseconds = settings.DelayMs, RandomMarginPercent = settings.RandomMarginPercent }, Random.Shared);

        if (context.FakeOutsideCalls || context.Mode == RunMode.Preview)
        {
            context.StepNote = $"Would {method} {url} in {delay.TotalMilliseconds:0} ms (outside calls are faked)";
            return Task.CompletedTask;
        }

        context.Callbacks.Add(new ScheduledCallback(method, url, headers, body, delay, Math.Clamp(settings.Retries, 0, 10)));
        context.StepNote = $"{method} {url} in {delay.TotalMilliseconds:0} ms";
        return Task.CompletedTask;
    }
}
