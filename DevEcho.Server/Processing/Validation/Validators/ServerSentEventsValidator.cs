using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>At least one event with a name or data (rows with neither are skipped, and none at all fails the request).</summary>
public sealed class ServerSentEventsValidator : IProcessorValidator
{
    public string Type => ServerSentEventsProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        var rows = s.Rows("events");
        if (!s.HasError("events") && !rows.Any(r => !r.IsEmpty("data") || !r.IsEmpty("event")))
        {
            s.Error("events", "Add at least one event with some data.");
        }
    }
}
