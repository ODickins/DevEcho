using System.Text.RegularExpressions;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Each row has an operation name (or *) and either Data or an Error; Data written out (no {{ }}) must be JSON.</summary>
public sealed partial class GraphQlValidator : IProcessorValidator
{
    public string Type => GraphQlProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("operations"))
        {
            row.Check("operation", value => value.Trim() == "*" || OperationName().IsMatch(value.Trim())
                ? null
                : "Use the operation's name (letters, digits and _), or * for any operation.");
            if (row.IsEmpty("data") && row.IsEmpty("error"))
            {
                row.Error("data", "Write the data to answer with, or an error message.");
            }

            row.Json("data");
        }
    }

    [GeneratedRegex("^[_A-Za-z][_0-9A-Za-z]*$")]
    private static partial Regex OperationName();
}
