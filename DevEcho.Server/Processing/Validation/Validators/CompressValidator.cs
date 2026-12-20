using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Compress works on the body that's already written, so it goes after the body writer; streamed bodies can't be compressed.</summary>
public sealed class CompressValidator : IProcessorValidator
{
    public string Type => CompressProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!step.Step.Enabled)
        {
            return;
        }

        if (step.Later.FirstOrDefault(l => l.IsBodyWriter && l.Enabled) is { } writer)
        {
            s.Errors.TryAdd($"{step.Step.Path}.type", $"This compresses the body, but {writer.Label} writes it later. Move this step below it.");
        }
        else if (step.Earlier.FirstOrDefault(l => l.Enabled && (l.Is(SlowStreamProcessor.TypeName) || l.Is(ServerSentEventsProcessor.TypeName))) is { } stream)
        {
            s.Errors.TryAdd($"{step.Step.Path}.type", $"{stream.Label} streams its body in pieces, which we don't compress. Remove this step.");
        }
    }
}
