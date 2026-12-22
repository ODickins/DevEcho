using DevEcho.Server.OpenApi;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>The spec is readable, and has something for this flow to be checked against. Where the step sits is checked by <see cref="BranchRules"/>.</summary>
public sealed class CheckResponseValidator : IProcessorValidator
{
    public string Type => CheckResponseProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.MaxLength("pathPrefix", 500);
        if (!s.IsEmpty("openApi") && !s.HasError("openApi"))
        {
            try
            {
                OpenApiContract.Parse(s.Text("openApi")!);
            }
            catch (OpenApiSpecException ex)
            {
                s.Error("openApi", ex.Message);
            }
        }
    }
}
