using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Ranges and template (generic); Content-Type is used as written.</summary>
public sealed class SlowStreamValidator : IProcessorValidator
{
    public string Type => SlowStreamProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step) => CommonRules.ContentType(s);
}
