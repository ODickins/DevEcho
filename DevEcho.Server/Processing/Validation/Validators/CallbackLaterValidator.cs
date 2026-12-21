using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>URL required and a full http(s) URL when written out; the wait, margin included, within the 5 minute cap.</summary>
public sealed class CallbackLaterValidator : IProcessorValidator
{
    public string Type => CallbackLaterProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("url"))
        {
            CommonRules.TemplatedUrl(s);
        }

        DelayValidator.WaitWithinCap(s, "delayMs", "randomMarginPercent");
    }
}
