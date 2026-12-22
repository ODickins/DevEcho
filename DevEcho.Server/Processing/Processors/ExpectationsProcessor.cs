using DevEcho.Server.Expectations;

namespace DevEcho.Server.Processing.Processors;

public sealed class ExpectationsSettings
{
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
}

/// <summary>Records that this step ran, so a test can ask the admin API how many times it was called.</summary>
public sealed class ExpectationsProcessor(ScribanRenderer renderer, ExpectationLog log, TimeProvider time) : Processor<ExpectationsSettings>
{
    public const string TypeName = "expectations";

    public override string Type => TypeName;
    public override string Name => "Expectations";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Records each call under a name, so a test can ask \"was this called 3 times?\" through the admin API.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("name", "Record as", "", "A name to ask about later, e.g. sms-sent. Steps in other flows can share it.") with { Required = true },
        Field.ScribanLine("value", "Also record", "", "Optional Scriban, e.g. {{ request.json.to }}. Lets a test ask about one value: ?value=447700900123."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ExpectationsSettings settings, CancellationToken cancellationToken)
    {
        var name = settings.Name.Trim();
        if (name.Length == 0)
        {
            throw new ProcessorException("Record as is empty. Give the expectation a name, e.g. sms-sent.");
        }

        var value = string.IsNullOrWhiteSpace(settings.Value) ? null : renderer.Render(settings.Value, context).Trim() is { Length: > 0 } v ? v : null;
        if (context.Mode != RunMode.Live)
        {
            // Tests, debugging and previews don't count, so they can't spoil a real test's numbers.
            context.StepNote = $"Would record a call to {name}{(value is null ? "" : $" ({value})")}; not counted outside real requests";
            return Task.CompletedTask;
        }

        var request = context.Request;
        log.Record(name, new RecordedCall(time.GetUtcNow().UtcDateTime, request.Method, request.Path,
            string.IsNullOrEmpty(request.QueryString) ? null : request.QueryString, request.Id, context.Flow.Id, context.Flow.Name, value));
        var (count, _) = log.Get(name);
        context.StepNote = $"Recorded call {count} to {name}{(value is null ? "" : $" ({value})")}";
        return Task.CompletedTask;
    }
}
