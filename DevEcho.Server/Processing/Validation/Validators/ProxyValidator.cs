using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Base URL required, written out (not a template), full http(s); rewritten path set when rewriting; timeout 100 ms–5 min; dropped headers are header names.</summary>
public sealed class ProxyValidator : IProcessorValidator
{
    public string Type => ProxyProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("baseUrl") && s.Literal("baseUrl"))
        {
            CommonRules.TemplatedUrl(s, "baseUrl");
        }

        if (s.IsVisible("path") && s.IsEmpty("path"))
        {
            // Rewriting to an empty path quietly sends the request's own path instead.
            s.Error("path", "Enter the path to send to, or choose Same path as the request.");
        }

        CommonRules.OutboundTimeout(s);
        s.HeaderNameList("dropHeaders");
    }
}
