using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// Base path starts with / and has no spaces or {**}; issuer URL is a full http(s) URL; client ids appear once and their
/// redirect URIs are absolute URLs.
/// </summary>
public sealed class OAuthServerValidator : IProcessorValidator
{
    public string Type => OAuthServerProcessor.TypeName;
    private static readonly string[] BlockedSchemes = ["javascript", "data", "vbscript", "file"];

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Literal("issuerPath"))
        {
            s.Check("issuerPath", value =>
            {
                var path = value.Trim();
                if (!path.StartsWith('/'))
                {
                    return "Start the base path with /, e.g. /oauth.";
                }

                return path.Any(char.IsWhiteSpace) || path.Contains('{') || path.Contains('?')
                    ? "Write just the path, e.g. /oauth, without spaces, {**endpoint} or a query."
                    : null;
            });
        }

        if (s.Literal("issuerUrl"))
        {
            s.HttpUrl("issuerUrl");
        }

        foreach (var row in s.Rows("clients"))
        {
            if (row.IsEmpty("clientId"))
            {
                if (!row.IsEmpty("redirectUris"))
                {
                    row.Error("clientId", "Give this client an id, or remove the row.");
                }

                continue;
            }

            row.Check("redirectUris", value =>
            {
                foreach (var uri in value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || BlockedSchemes.Contains(parsed.Scheme, StringComparer.OrdinalIgnoreCase))
                    {
                        return $"\"{uri}\" isn't an absolute URL such as http://localhost:3000/callback.";
                    }
                }

                return null;
            });
        }

        s.UniqueInRows("clients", "clientId", id => $"Client {id} is already listed. Each client id appears once.");
        foreach (var row in s.Rows("claims"))
        {
            if (row.Value("name") is "iss" or "sub" or "aud" or "exp" or "iat" or "nbf")
            {
                row.Error("name", $"We set {row.Value("name")} ourselves. Use another claim name.");
            }
        }
    }
}
