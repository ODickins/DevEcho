using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>At least one part; Content-Types used as written; a written boundary follows RFC 2046 (1-70 safe characters).</summary>
public sealed class MultipartResponseValidator : IProcessorValidator
{
    public string Type => MultipartResponseProcessor.TypeName;
    private const string BoundaryChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789'()+_,-./:=?";

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Rows("parts").Count == 0)
        {
            s.Error("parts", "Add at least one part.");
        }

        foreach (var row in s.Rows("parts"))
        {
            CommonRules.ContentType(row);
        }

        s.Check("boundary", value =>
            value.Trim().Length is >= 1 and <= 70 && value.Trim().All(c => BoundaryChars.Contains(c))
                ? null
                : "Use up to 70 letters, digits or '()+_,-./:=? for the boundary, or leave it empty.");
    }
}
