using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The header is a valid header name, written out.</summary>
public sealed class IdempotencyKeyValidator : IProcessorValidator
{
    public string Type => IdempotencyKeyProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step) => s.HeaderName("headerName");
}
