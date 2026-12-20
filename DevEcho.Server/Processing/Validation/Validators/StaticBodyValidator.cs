using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The body is sent as written, so nothing in it is checked; the content type comes from the list.</summary>
public sealed class StaticBodyValidator : IProcessorValidator
{
    public string Type => StaticBodyProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
    }
}
