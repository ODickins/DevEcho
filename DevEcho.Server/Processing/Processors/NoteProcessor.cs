namespace DevEcho.Server.Processing.Processors;

public sealed class NoteSettings
{
    public string Text { get; set; } = "";
}

/// <summary>
/// Does nothing when the flow runs. It keeps a comment in the branch for whoever reads or edits it next:
/// why a step is there, what a client expects, a ticket to follow up.
/// </summary>
public sealed class NoteProcessor : Processor<NoteSettings>
{
    public const string TypeName = "note";

    /// <summary>A note is for people; this keeps flows and exports from carrying a whole document.</summary>
    public const int MaxLength = 4000;

    public override string Type => TypeName;
    public override string Name => "Note";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "Does nothing when the flow runs. Leaves a comment in the branch for whoever reads it next.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.LongText("text", "Note", "", $"Plain text, up to {MaxLength} characters. Not a template; it never runs or reaches the response.") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, NoteSettings settings, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
