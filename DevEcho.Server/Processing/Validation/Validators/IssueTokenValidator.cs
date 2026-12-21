using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A secret is required (generic); claim names are written out, set once, and each row with a value has a name.</summary>
public sealed class IssueTokenValidator : IProcessorValidator
{
    public string Type => IssueTokenProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("claims"))
        {
            if (row.IsEmpty("name"))
            {
                if (!row.IsEmpty("value"))
                {
                    row.Error("name", "Name this claim, e.g. role, or remove the row.");
                }

                continue;
            }

            row.Literal("name");
        }

        s.UniqueInRows("claims", "name", name => $"The {name} claim is already set in an earlier row. Keep one of them.");
    }
}
