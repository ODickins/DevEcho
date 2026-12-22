using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Channel and Body are required (generic checks); a written channel is at most 200 characters; a detail with a value needs a name.</summary>
public sealed class PostToInboxValidator : IProcessorValidator
{
    public string Type => PostToInboxProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsTemplate("channel") && s.Value("channel").Length > 200)
        {
            s.Error("channel", "Keep this to 200 characters.");
        }

        foreach (var row in s.Rows("details"))
        {
            // A row that is still blank is left out when the step runs.
            if (!row.IsEmpty("value"))
            {
                row.Required("name", "Give this detail a name.");
            }
        }
    }
}
