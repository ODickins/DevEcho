using System.Text.RegularExpressions;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// The provider is a slug (the provider itself may be added later, e.g. by the identity seed after the flows); lists and
/// claims are written out; each claim row has a name used once.
/// </summary>
public sealed partial class IdentityCheckValidator : IProcessorValidator
{
    public string Type => IdentityCheckProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("provider") && s.Literal("provider") && !Slug().IsMatch(s.Value("provider").ToLowerInvariant()))
        {
            s.Error("provider", "Use the provider's slug from the Identity page, such as entra: lowercase letters, digits and dashes.");
        }

        s.Literal("audience");
        s.Literal("groups");
        s.Literal("roles");
        s.Literal("scopes");
        foreach (var row in s.Rows("claims"))
        {
            row.Required("name", "Enter a claim name, or remove the row.");
            row.Literal("name");
            row.Literal("value");
        }

        s.UniqueInRows("claims", "name", name => $"{name} is already in an earlier row. Keep one of them.");
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();
}
