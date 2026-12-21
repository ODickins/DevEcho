using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>At least one outcome with a weight above 0.</summary>
public sealed class WeightedRandomValidator : IProcessorValidator
{
    public string Type => WeightedRandomProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        var rows = s.Rows("outcomes");
        if (rows.Count > 0 && rows.All(r => (r.Number("weight") ?? 0) <= 0) && !s.HasError("outcomes"))
        {
            s.Error("outcomes", "Give at least one outcome a weight above 0, or nothing can be picked.");
        }
    }
}
