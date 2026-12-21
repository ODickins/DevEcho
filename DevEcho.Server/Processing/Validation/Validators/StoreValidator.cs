using System.Globalization;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// Store name written out; key required (template allowed); Forget after is a choice or a positive time span;
/// at least one action, each naming a written field; Add to needs a number.
/// </summary>
public sealed class StoreValidator : IProcessorValidator
{
    public string Type => StoreProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Literal("storeName");
        foreach (var (path, problem) in StoreProcessor.CheckSettings(s.Settings))
        {
            s.Errors.TryAdd(s.PathOf(path), problem);
        }

        foreach (var row in s.Rows("actions"))
        {
            row.Literal("field");
        }

        if (!s.HasError("forgetAfter") && s.Text("forgetAfter") is { Length: > 0 } ttl
            && (!TimeSpan.TryParse(ttl, CultureInfo.InvariantCulture, out var span) || span <= TimeSpan.Zero))
        {
            s.Error("forgetAfter", "Pick how long to keep values from the list.");
        }
    }
}
