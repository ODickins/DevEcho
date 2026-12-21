using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The text is required (generic) and kept to a readable length. It is never a template, so {{ }} is fine.</summary>
public sealed class NoteValidator : IProcessorValidator
{
    public string Type => NoteProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Text("text") is { Length: > NoteProcessor.MaxLength } text)
        {
            s.Error("text", $"Keep notes to {NoteProcessor.MaxLength} characters; this one has {text.Length}.");
        }
    }
}
