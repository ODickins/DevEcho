using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// The expression parses; the response-body source needs a body writer before it; a result going into the body
/// can't be overwritten by a body writer after it.
/// </summary>
public sealed class TransformJsonValidator : IProcessorValidator
{
    public string Type => TransformJsonProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("expression") && !s.HasError("expression"))
        {
            var language = s.Value("language") is { Length: > 0 } l ? l : "jmespath";
            if (TransformJsonProcessor.Check(language, s.Value("expression")) is { } problem)
            {
                s.Error("expression", problem);
            }
        }

        if (!step.Step.Enabled)
        {
            return;
        }

        if (s.Value("output") != "vars" && step.Later.FirstOrDefault(l => l.IsBodyWriter && l.Enabled) is { } writer)
        {
            s.Error("output", $"{writer.Label} writes the body after this, so the result would be lost. Move this step below it, or put the result in vars.");
        }

        if (s.Value("source") == "response" && !step.Earlier.Any(l => l.IsBodyWriter && l.Enabled))
        {
            s.Error("source", "No step before this one writes a body. Add a body writer above, or take the JSON from the request.");
        }

        if (s.Value("output") == "vars" && s.IsEmpty("saveAs"))
        {
            s.Error("saveAs", "Name the result, or nothing keeps it.");
        }
    }
}
