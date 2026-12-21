using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A secret is required (generic); a custom style needs a written header name, and its prefix is written out.</summary>
public sealed class VerifySignatureValidator : IProcessorValidator
{
    public string Type => VerifySignatureProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsVisible("headerName"))
        {
            return;
        }

        s.HeaderName("headerName");

        s.Literal("prefix");
    }
}
