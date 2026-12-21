using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A custom header is a valid header name; the signed result needs a name so the Webhook can send it.</summary>
public sealed class WebhookSignatureValidator : IProcessorValidator
{
    public string Type => WebhookSignatureProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.IsVisible("headerName"))
        {
            s.HeaderName("headerName");
        }

        if (s.IsEmpty("saveAs"))
        {
            s.Error("saveAs", "Name the result, so a Webhook step can send the signature and payload.");
        }
    }
}
