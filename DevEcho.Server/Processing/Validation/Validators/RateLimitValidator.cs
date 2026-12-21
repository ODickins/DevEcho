using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Ranges (generic); the body when limited is sent as application/json, so a written body must be JSON.</summary>
public sealed class RateLimitValidator : IProcessorValidator
{
    public string Type => RateLimitProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        // Key and body are compile-checked generically; a written key (no {{ }}) puts every caller in one count, which is allowed.
        if (!s.IsTemplate("body") && ValueChecks.Json(s.Text("body")) is { } problem)
        {
            s.Error("body", $"We send this body as application/json. {problem}");
        }
    }
}
