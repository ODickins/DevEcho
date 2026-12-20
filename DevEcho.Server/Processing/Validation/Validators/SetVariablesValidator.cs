using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Each row with a value has a name; names are vars identifiers and appear once; values compile as expressions (generic).</summary>
public sealed class SetVariablesValidator : IProcessorValidator
{
    public string Type => SetVariablesProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("variables"))
        {
            if (row.IsEmpty("name"))
            {
                if (!row.IsEmpty("value"))
                {
                    row.Error("name", "Give this variable a name, or remove the row.");
                }

                continue;
            }

            row.Identifier("name");
        }

        s.UniqueInRows("variables", "name", name => $"vars.{name} is already set in an earlier row. Use another name, or remove one.");
    }
}
