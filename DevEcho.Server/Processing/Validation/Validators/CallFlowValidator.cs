using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Values have names that work in vars. Whether the flow exists and doesn't lead back here is up to <see cref="DevEcho.Server.Flows.FlowCalls"/>, which knows the other flows.</summary>
public sealed class CallFlowValidator : IProcessorValidator
{
    public string Type => CallFlowProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("values"))
        {
            if (!row.IsEmpty("name"))
            {
                row.Identifier("name");
            }
            else if (!row.IsEmpty("value"))
            {
                row.Error("name", "Give this value a name, or remove the row.");
            }
        }

        s.UniqueInRows("values", "name", name => $"vars.{name} is already set in an earlier row. Use another name, or remove one.");
    }
}
