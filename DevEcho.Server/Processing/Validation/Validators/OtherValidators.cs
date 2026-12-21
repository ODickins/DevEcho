using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The condition is optional and compile-checked (generic); nothing else to check.</summary>
public sealed class BreakpointValidator : IProcessorValidator
{
    public string Type => BreakpointProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
    }
}

/// <summary>Tags are required and compile-checked (generic). Plain tags must leave at least one after trimming.</summary>
public sealed class TagRequestValidator : IProcessorValidator
{
    public string Type => TagRequestProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.HasError("tags") || s.IsTemplate("tags"))
        {
            return;
        }

        if (!TagRequestProcessor.Split(s.Value("tags")).Any())
        {
            s.Error("tags", "Add at least one tag, e.g. happy path.");
        }
    }
}

/// <summary>Only a switch, checked by the generic rules.</summary>
public sealed class SnapshotValidator : IProcessorValidator
{
    public string Type => SnapshotProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
    }
}

/// <summary>The text is required (generic) and kept to a readable length, like a Note.</summary>
public sealed class TodoValidator : IProcessorValidator
{
    public string Type => TodoProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Text("text") is { Length: > NoteProcessor.MaxLength } text)
        {
            s.Error("text", $"Keep this to {NoteProcessor.MaxLength} characters; it has {text.Length}.");
        }
    }
}

/// <summary>The address must be a real http(s) URL: the editor opens it as written, so it can't be a template.</summary>
public sealed class LinkValidator : IProcessorValidator
{
    public string Type => LinkProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.HasError("url") && s.IsTemplate("url"))
        {
            s.Error("url", "Links open as written, so they can't use templates.");
        }

        s.HttpUrl("url");
        s.MaxLength("url", 2000);
        s.MaxLength("label", SectionProcessor.MaxTitleLength);
    }
}

/// <summary>The title is required (generic) and short enough for a pill.</summary>
public sealed class SectionValidator : IProcessorValidator
{
    public string Type => SectionProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step) => s.MaxLength("title", SectionProcessor.MaxTitleLength);
}
