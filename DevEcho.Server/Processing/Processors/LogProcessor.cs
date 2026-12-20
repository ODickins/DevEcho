namespace DevEcho.Server.Processing.Processors;

public sealed class LogSettings
{
    public string Message { get; set; } = "Got {{ request.method }} {{ request.path }}";
    public string Level { get; set; } = "info";
}

/// <summary>Writes a templated line into the request's History trace (and the server log), to help with debugging.</summary>
public sealed class LogProcessor(ScribanRenderer renderer, ILogger<LogProcessor> logger) : Processor<LogSettings>
{
    public const string TypeName = "log";
    private const int MaxLength = 4000;

    public override string Type => TypeName;
    public override string Name => "Log";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Writes a message you template into History's step trace and the server log, to help with debugging.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Template("message", "Message", "Got {{ request.method }} {{ request.path }}", "Scriban. Shown on this step in History.") with { Required = true },
        Field.Select("level", "Level", ["info=Info", "warning=Warning", "error=Error"]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, LogSettings settings, CancellationToken cancellationToken)
    {
        var message = renderer.Render(settings.Message, context).Trim();
        if (message.Length > MaxLength)
        {
            message = message[..MaxLength] + "…";
        }

        var level = settings.Level switch { "warning" => LogLevel.Warning, "error" => LogLevel.Error, _ => LogLevel.Information };
        if (context.Mode != RunMode.Preview)
        {
            logger.Log(level, "Flow {Flow}: {Message}", context.Flow.Name, message);
        }

        context.StepNote = settings.Level switch { "warning" => "Warning: ", "error" => "Error: ", _ => "" } + message;
        return Task.CompletedTask;
    }
}
