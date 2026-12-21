using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Base URL is a full http(s) URL (not a template: it's used as written); the store name is a plain name.</summary>
public sealed class RecordReplayValidator : IProcessorValidator
{
    public string Type => RecordReplayProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Literal("baseUrl"))
        {
            CommonRules.TemplatedUrl(s, "baseUrl");
        }

        if (s.Literal("storeName"))
        {
            s.MaxLength("storeName", 100);
        }

        s.HeaderNameList("dropHeaders");
    }
}
