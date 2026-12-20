using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// ETag from a template needs the template; a written Last-Modified must be a date; an ETag worked out from the body
/// must come after the body writer.
/// </summary>
public sealed class ConditionalResponseValidator : IProcessorValidator
{
    public string Type => ConditionalResponseProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Date("lastModified");

        if ((s.Text("etag") is { Length: > 0 } etag ? etag : "auto") == "auto" && step.Step.Enabled
            && step.Later.FirstOrDefault(l => l.IsBodyWriter && l.Enabled) is { } writer)
        {
            s.Errors.TryAdd($"{step.Step.Path}.type",
                $"This works out the ETag from the body, but the body is written later by {writer.Label}. Move this step below it.");
        }
    }
}
