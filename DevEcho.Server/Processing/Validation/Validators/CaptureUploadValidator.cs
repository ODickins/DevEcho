using DevEcho.Server.Data;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Keep in is required (generic), written out, and at most 100 characters.</summary>
public sealed class CaptureUploadValidator : IProcessorValidator
{
    public string Type => CaptureUploadProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Literal("bucket"))
        {
            s.MaxLength("bucket", CapturedUploadLimits.BucketLength);
        }
    }
}
