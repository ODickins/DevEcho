using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A file path is required; a written path stays inside the fixtures folder (no .. or drive letters); Content-Type is used as written.</summary>
public sealed class StaticFileValidator : IProcessorValidator
{
    public string Type => StaticFileProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Check("path", value =>
        {
            var relative = value.Trim().Replace('\\', '/').TrimStart('/');
            if (relative.Length == 0)
            {
                return "Enter a file inside the fixtures folder, e.g. users/1.json.";
            }

            return relative.Split('/').Any(part => part == "..") || relative.Contains(':')
                ? "Use a path inside the fixtures folder, without .. or a drive letter."
                : null;
        });

        CommonRules.ContentType(s);
    }
}
