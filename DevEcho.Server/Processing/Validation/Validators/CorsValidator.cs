using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// All settings are used as written. Origins: * or scheme://host[:port] with no path (they're compared with the Origin
/// header exactly); methods are method names; allowed and exposed headers are header names (* allowed for allowed).
/// </summary>
public sealed class CorsValidator : IProcessorValidator
{
    public string Type => CorsProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Required("allowedOrigins", "List the origins that may call this mock, e.g. http://localhost:3000, or * for any.") && s.Literal("allowedOrigins"))
        {
            s.Check("allowedOrigins", Origins);
        }

        if (s.Literal("allowedMethods"))
        {
            s.Check("allowedMethods", value =>
                ValueChecks.SplitList(value).FirstOrDefault(m => ValueChecks.HeaderName(m) is not null) is { } bad
                    ? $"\"{bad}\" is not a method name. Separate methods with commas, e.g. GET, POST."
                    : null);
        }

        s.HeaderNameList("allowedHeaders", allowStar: true);
        s.HeaderNameList("exposeHeaders");
    }

    private static string? Origins(string value)
    {
        foreach (var origin in ValueChecks.SplitList(value))
        {
            if (origin == "*")
            {
                continue;
            }

            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrEmpty(uri.Host))
            {
                return $"\"{origin}\" is not an origin. Use scheme, host and port only, e.g. http://localhost:3000.";
            }

            if (uri.AbsolutePath != "/" || origin.EndsWith('/') || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            {
                return $"\"{origin}\" has a path. Browsers send the origin without one, so use {uri.Scheme}://{uri.Authority}.";
            }
        }

        return null;
    }
}
