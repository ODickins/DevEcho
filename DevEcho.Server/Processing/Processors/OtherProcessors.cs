using System.Text.Json;
using DevEcho.Server.Debugging;

namespace DevEcho.Server.Processing.Processors;

public sealed class BreakpointSettings
{
    public string When { get; set; } = "";
}

/// <summary>
/// Does nothing when the flow runs for real. In the debugger, Run to next pause stops straight after it, so you
/// can look at the state at this point without stepping through everything above it.
/// </summary>
public sealed class BreakpointProcessor(ScribanRenderer renderer) : Processor<BreakpointSettings>
{
    public const string TypeName = "breakpoint";

    public override string Type => TypeName;
    public override string Name => "Breakpoint";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "Debug stops here on its own. Does nothing for real requests or in Test.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("when", "Only when (expression)", ProcessorFieldKinds.Expression, "",
            "Optional. Pause only when this is true, e.g. request.json.amount > 100. Leave empty to always pause."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, BreakpointSettings settings, CancellationToken cancellationToken)
    {
        if (context.Mode != RunMode.Debug)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(settings.When) || IsTrue(renderer.Evaluate(settings.When, context)))
        {
            context.PauseRequested = true;
            context.StepNote = "Paused here";
        }
        else
        {
            context.StepNote = "Didn't pause: the condition was false";
        }

        return Task.CompletedTask;
    }

    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0 && !s.Equals("false", StringComparison.OrdinalIgnoreCase),
        int i => i != 0,
        long l => l != 0,
        double d => d != 0,
        decimal m => m != 0,
        _ => true,
    };
}

public sealed class TagRequestSettings
{
    public string Tags { get; set; } = "";
}

/// <summary>Adds labels to the request's History entry, so History can be filtered by them.</summary>
public sealed class TagRequestProcessor(ScribanRenderer renderer) : Processor<TagRequestSettings>
{
    public const string TypeName = "tag-request";

    /// <summary>Longest tag kept; longer ones are cut.</summary>
    public const int MaxTagLength = 40;

    /// <summary>Most tags one request keeps, across all its Tag request steps.</summary>
    public const int MaxTags = 10;

    public override string Type => TypeName;
    public override string Name => "Tag request";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "Adds labels such as \"happy path\" to this request in History, so you can filter History by them.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.ScribanLine("tags", "Tags", "", $"Separate tags with commas. Templates work, e.g. {{{{ request.json.type }}}}. Up to {MaxTags} per request, {MaxTagLength} characters each.") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, TagRequestSettings settings, CancellationToken cancellationToken)
    {
        var added = new List<string>();
        foreach (var tag in Split(renderer.Render(settings.Tags, context)))
        {
            if (context.Tags.Count >= MaxTags)
            {
                break;
            }

            if (!context.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                context.Tags.Add(tag);
                added.Add(tag);
            }
        }

        context.StepNote = added.Count == 0 ? "No new tags" : $"Tagged {string.Join(", ", added)}";
        return Task.CompletedTask;
    }

    /// <summary>The tags in a comma-separated list: trimmed and cut to length.</summary>
    public static IEnumerable<string> Split(string text) =>
        text.Split(',')
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Select(t => t.Length > MaxTagLength ? t[..MaxTagLength].TrimEnd() : t);
}

public sealed class SnapshotSettings
{
    public bool IncludeStore { get; set; } = true;
}

/// <summary>Keeps vars, the response so far and the store with this step in History, without changing anything.</summary>
public sealed class SnapshotProcessor : Processor<SnapshotSettings>
{
    public const string TypeName = "snapshot";

    /// <summary>Largest snapshot kept, as JSON. Bigger ones are replaced with a note, so History stays small.</summary>
    public const int MaxBytes = 256 * 1024;

    public override string Type => TypeName;
    public override string Name => "Snapshot";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "Saves vars, the response so far and the store into History at this point. Changes nothing.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Switch("includeStore", "Include the store", true, "Stateful store values this flow can see (up to 200 keys per store)."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SnapshotSettings settings, CancellationToken cancellationToken)
    {
        var state = DebugSnapshot.State(context, settings.IncludeStore);
        var size = JsonSerializer.SerializeToUtf8Bytes(state).Length;
        if (size > MaxBytes)
        {
            context.StepSnapshot = new System.Text.Json.Nodes.JsonObject { ["too_large"] = true, ["bytes"] = size };
            context.StepNote = $"Snapshot too large to keep ({size / 1024} KB, limit {MaxBytes / 1024} KB)";
        }
        else
        {
            context.StepSnapshot = state;
            context.StepNote = "Saved a snapshot";
        }

        return Task.CompletedTask;
    }
}

public sealed class TodoSettings
{
    public string Text { get; set; } = "";
}

/// <summary>A note for unfinished work: the flow gets a To do badge on the Flows page until the step is removed.</summary>
public sealed class TodoProcessor : Processor<TodoSettings>
{
    public const string TypeName = "todo";

    public override string Type => TypeName;
    public override string Name => "To do";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "A reminder of unfinished work. The flow shows a To do badge on the Flows page until you remove it.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.LongText("text", "What's left to do", "", $"Plain text, up to {NoteProcessor.MaxLength} characters. Shown on the Flows page.") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, TodoSettings settings, CancellationToken cancellationToken)
    {
        var text = settings.Text.Trim();
        context.StepNote = "Still to do: " + (text.Length > 200 ? text[..200] + "…" : text);
        return Task.CompletedTask;
    }
}

public sealed class LinkSettings
{
    public string Url { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>A link to a spec, ticket or the real API's docs, opened from the editor. Does nothing when the flow runs.</summary>
public sealed class LinkProcessor : Processor<LinkSettings>
{
    public const string TypeName = "link";

    public override string Type => TypeName;
    public override string Name => "Link";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "A clickable link to a spec, ticket or the real API's docs. Does nothing when the flow runs.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("url", "URL", "", "An http or https address.") with { Required = true },
        Field.Text("label", "Label", "", "Optional. Shown instead of the address."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, LinkSettings settings, CancellationToken cancellationToken)
    {
        context.StepNote = string.IsNullOrWhiteSpace(settings.Label) ? settings.Url.Trim() : $"{settings.Label.Trim()} ({settings.Url.Trim()})";
        return Task.CompletedTask;
    }
}

public sealed class SectionSettings
{
    public string Title { get; set; } = "";
}

/// <summary>A heading for the steps after it, up to the next section. The editor can fold them away. Does nothing when the flow runs.</summary>
public sealed class SectionProcessor : Processor<SectionSettings>
{
    public const string TypeName = "section";

    /// <summary>Section titles go on a pill, so they stay short.</summary>
    public const int MaxTitleLength = 60;

    public override string Type => TypeName;
    public override string Name => "Section";
    public override string Category => ProcessorCategories.Other;
    public override string Description => "A heading for the steps after it. Fold it in the editor to hide them. Does nothing when the flow runs.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("title", "Title", "", $"Shown on the step's pill, up to {MaxTitleLength} characters.") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SectionSettings settings, CancellationToken cancellationToken)
    {
        context.StepNote = settings.Title.Trim();
        return Task.CompletedTask;
    }
}
