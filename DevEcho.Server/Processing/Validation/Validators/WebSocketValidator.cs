using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Rules other than "anything" need a pattern; regex patterns must compile.</summary>
public sealed class WebSocketValidator : IProcessorValidator
{
    public string Type => WebSocketProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("rules"))
        {
            var match = row.Value("match");
            if (match != "any" && match != "contains" && row.IsEmpty("pattern"))
            {
                row.Error("pattern", match == "json" ? "Write the JSON field to look for, e.g. type or data.id." : "Write the text to compare with.");
            }

            if (match == "regex")
            {
                row.Regex("pattern");
            }
        }
    }
}
