using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Record as is required (generic) and written out with no / ? or #: tests ask for it by that exact name in a URL.</summary>
public sealed class ExpectationsValidator : IProcessorValidator
{
    public string Type => ExpectationsProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Literal("name"))
        {
            // Tests ask GET {admin}/api/expectations/{name}, so a / would make it unreachable.
            s.Check("name", value => value.Contains('/') || value.Contains('?') || value.Contains('#')
                ? "Tests ask for this name in a URL, so leave out / ? and #. Use e.g. sms-sent."
                : null);
        }
    }
}
