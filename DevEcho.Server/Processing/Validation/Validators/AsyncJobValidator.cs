using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Start: the result Content-Type is used as written. Status: nothing beyond the generic checks.</summary>
public sealed class AsyncJobValidator : IProcessorValidator
{
    public string Type => AsyncJobProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.IsVisible("resultContentType"))
        {
            CommonRules.ContentType(s, "resultContentType");
        }
    }
}
