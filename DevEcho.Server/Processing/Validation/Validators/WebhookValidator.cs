using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>URL required and a full http(s) URL when written out; timeout 100 ms–5 min. Headers, body and saveAs are checked generically and per branch.</summary>
public sealed class WebhookValidator : IProcessorValidator
{
    public string Type => WebhookProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("url"))
        {
            CommonRules.TemplatedUrl(s);
        }

        CommonRules.OutboundTimeout(s);
    }
}
