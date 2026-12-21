using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Template compiles (generic); content type is used as written, so it must be a real content type.</summary>
public sealed class ScribanBodyValidator : IProcessorValidator
{
    public string Type => ScribanBodyProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step) => CommonRules.ContentType(s);
}
