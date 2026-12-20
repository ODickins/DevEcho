using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Location is required (generic); written out it must be a URL or a path with no spaces or line breaks.</summary>
public sealed class RedirectValidator : IProcessorValidator
{
    public string Type => RedirectProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Check("location", value =>
        {
            var text = value.Trim();
            if (ValueChecks.HeaderValue(text) is { } problem)
            {
                return problem;
            }

            if (text.Any(char.IsWhiteSpace))
            {
                return "A location can't contain spaces. Encode them as %20.";
            }

            return Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out _)
                ? null
                : $"\"{text}\" is not a URL or path. Use one like https://example.com/next or /orders/1.";
        });
    }
}
