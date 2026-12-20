using System.Globalization;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>At least one response; a written status is a whole number 200–599; Content-Type is used as written.</summary>
public sealed class SequenceValidator : IProcessorValidator
{
    public string Type => SequenceProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("responses"))
        {
            row.Check("status", value =>
                int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var status) && status is >= 200 and <= 599
                    ? null
                    : "Use a status between 200 and 599, or leave it empty to keep the one from Response setup.");
            CommonRules.ContentType(row);
        }
    }
}
