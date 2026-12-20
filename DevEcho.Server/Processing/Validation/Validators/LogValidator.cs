using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The message is required and compile-checked (generic); nothing else to check.</summary>
public sealed class LogValidator : IProcessorValidator
{
    public string Type => LogProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
    }
}
