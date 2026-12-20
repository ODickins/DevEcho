using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A file must be uploaded; Content-Type is used as written.</summary>
public sealed class FileDownloadValidator : IProcessorValidator
{
    public string Type => FileDownloadProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (Guid.TryParse(s.Value("fileId"), out var id) && id == Guid.Empty)
        {
            s.Error("fileId", "Upload a file to send.");
        }

        CommonRules.ContentType(s);
    }
}
