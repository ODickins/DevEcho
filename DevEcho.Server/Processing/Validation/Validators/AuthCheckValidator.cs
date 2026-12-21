using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// JWT: HMAC needs a secret, RSA needs a readable PEM public key, issuer and audience are written out.
/// Basic: at least one user, each with a username used once. API key: a header name and at least one key.
/// </summary>
public sealed class AuthCheckValidator : IProcessorValidator
{
    public string Type => AuthCheckProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        switch (s.Text("mode"))
        {
            case "basic":
                if (!s.HasError("users") && s.Rows("users").Count == 0)
                {
                    s.Error("users", "Add at least one user who can sign in.");
                }

                foreach (var row in s.Rows("users"))
                {
                    row.Required("username", "Enter a username, or remove the row.");
                    row.Literal("username");
                    row.Literal("password");
                }

                s.UniqueInRows("users", "username", name => $"{name} is already in an earlier row. Keep one of them.");
                break;
            case "apiKey":
                s.HeaderName("headerName");
                if (!s.IsEmpty("apiKeys") && s.Literal("apiKeys")
                    && ValueChecks.SplitList(s.Text("apiKeys")).Count == 0)
                {
                    s.Error("apiKeys", "List the keys we accept, separated by commas.");
                }

                break;
            default:
                s.Literal("issuer");
                s.Literal("audience");
                if (s.IsVisible("publicKey") && s.Literal("publicKey") && ValueChecks.RsaPublicKey(s.Text("publicKey")) is { } problem)
                {
                    s.Error("publicKey", problem);
                }

                break;
        }
    }
}
