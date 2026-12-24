using System.Globalization;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Ranges and choices (generic); Retry-After is written out as whole seconds or an HTTP date; "cut the body short" needs a body writer in the branch.</summary>
public sealed class FaultInjectionValidator : IProcessorValidator
{
    public string Type => FaultInjectionProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.IsVisible("retryAfter") && !s.IsEmpty("retryAfter") && s.Literal("retryAfter"))
        {
            s.Check("retryAfter", value =>
                long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || DateTimeOffset.TryParseExact(value.Trim(), "r", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null
                    : "Use a number of seconds, e.g. 30, or an HTTP date such as Tue, 15 Nov 1994 08:12:31 GMT.");
        }

        // Cut the body short sends half of the body; with no body writer in the branch there is nothing to cut.
        if (step.Step.Enabled && s.Text("fault") == "truncate" && !step.Branch.Any(b => (b.IsBodyWriter || b.Is(CallFlowProcessor.TypeName)) && b.Enabled))
        {
            s.Error("fault", "Cut the body short needs a body. Add a body writer to this branch, or pick another fault.");
        }
    }
}
