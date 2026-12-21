using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// Checks on a single value. Each returns a short message saying what to fix, or null when the value is fine.
/// <see cref="SettingsScope"/> wraps them for processor settings; they're public so tests and other checks can use them directly.
/// </summary>
public static class ValueChecks
{
    /// <summary>How long a regular expression may run in a check before we give up on it.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>True when the text holds a Scriban tag, so it's filled in per request rather than used as written.</summary>
    public static bool IsTemplate(string? value) => value?.Contains("{{", StringComparison.Ordinal) == true;

    /// <summary>Compile-only check of a Scriban template.</summary>
    public static IReadOnlyList<string> Template(string? value) =>
        string.IsNullOrEmpty(value) ? [] : ScribanRenderer.Validate(value);

    /// <summary>Compile-only check of a Scriban expression written without braces.</summary>
    public static IReadOnlyList<string> Expression(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : ScribanRenderer.ValidateExpression(value);

    /// <summary>Whole number in [min, max]. Accepts numeric text ("200"), as older flows saved numbers that way.</summary>
    public static string? WholeNumber(JsonNode? node, double? min, double? max)
    {
        var range = min is { } lo && max is { } hi ? $" between {lo:0} and {hi:0}"
            : min is { } onlyLo ? $" of {onlyLo:0} or more"
            : max is { } onlyHi ? $" of {onlyHi:0} or less"
            : "";
        if (ReadNumber(node) is not { } n || double.IsNaN(n) || double.IsInfinity(n) || n != Math.Floor(n))
        {
            return $"Enter a whole number{range}.";
        }

        return (min is { } low && n < low) || (max is { } high && n > high) ? $"Enter a whole number{range}." : null;
    }

    /// <summary>The number in a JSON number or numeric text; null for anything else.</summary>
    public static double? ReadNumber(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        // Parsed JSON and values made in code (JsonValue.Create(500), an int) both read through their JSON text.
        if (value.GetValueKind() == JsonValueKind.Number
            && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            return d;
        }

        return value.TryGetValue<string>(out var s)
               && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>An absolute http:// or https:// URL with a host.</summary>
    public static string? HttpUrl(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "Enter a URL, e.g. https://api.example.com.";
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return $"\"{text}\" is not a full http:// or https:// URL, e.g. https://api.example.com.";
        }

        return text.Any(char.IsWhiteSpace) ? "A URL can't contain spaces. Encode them as %20." : null;
    }

    /// <summary>A host name or IP address, optionally with :port when <paramref name="allowPort"/> is set.</summary>
    public static string? HostName(string? value, bool allowPort = false)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "Enter a host name, e.g. smtp.example.com.";
        }

        var host = text;
        if (allowPort)
        {
            var colon = text.LastIndexOf(':');
            var bracket = text.LastIndexOf(']');
            if (colon > 0 && colon > bracket)
            {
                if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                {
                    return "The port after : must be a number between 1 and 65535.";
                }

                host = text[..colon];
            }
        }

        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            return allowPort
                ? $"\"{text}\" is not a host name. Use a name or IP address, e.g. smtp.example.com or smtp.example.com:587."
                : $"\"{text}\" is not a host name. Use a name or IP address only, e.g. smtp.example.com, without http:// or a port.";
        }

        return null;
    }

    /// <summary>An HTTP header (or method) name: an RFC 9110 token, so letters, digits and !#$%&amp;'*+-.^_`|~ only.</summary>
    public static string? HeaderName(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "Enter a header name.";
        }

        return text.All(IsTokenChar)
            ? null
            : $"\"{text}\" is not a valid header name. Use letters, digits and - only, e.g. X-Request-Id.";
    }

    /// <summary>A header value as written: no line breaks or other control characters.</summary>
    public static string? HeaderValue(string? value) =>
        value is not null && value.Any(c => c is '\r' or '\n' or '\0')
            ? "A header value can't contain line breaks."
            : null;

    /// <summary>A comma separated list of header names, e.g. "Authorization, Content-Type". "*" is allowed when <paramref name="allowStar"/> is set.</summary>
    public static string? HeaderNameList(string? value, bool allowStar = false)
    {
        foreach (var item in SplitList(value))
        {
            if (allowStar && item == "*")
            {
                continue;
            }

            if (HeaderName(item) is not null)
            {
                return $"\"{item}\" is not a valid header name. Separate names with commas, e.g. Authorization, Content-Type.";
            }
        }

        return null;
    }

    /// <summary>A media type such as application/json or text/plain; charset=utf-8.</summary>
    public static string? MediaType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        return MediaTypeHeaderValue.TryParse(text, out var parsed) && parsed.MediaType is { } media && media.Contains('/')
            ? null
            : $"\"{text}\" is not a content type. Use one like application/json or text/plain; charset=utf-8.";
    }

    /// <summary>Text that parses as JSON.</summary>
    public static string? Json(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            using var _ = JsonDocument.Parse(value);
            return null;
        }
        catch (JsonException ex)
        {
            return $"This is not valid JSON: {ex.Message}";
        }
    }

    /// <summary>A JSON schema, read the same way Validate request reads it.</summary>
    public static string? JsonSchema(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ValidateRequestProcessor.CheckSchema(value);

    /// <summary>An OpenAPI 3 description (JSON or YAML) with paths, read the same way Validate request reads it.</summary>
    public static string? OpenApi(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ValidateRequestProcessor.CheckOpenApi(value);

    /// <summary>A .NET regular expression. Compiled with a match timeout, so a slow pattern can't hold up a request.</summary>
    public static string? Regex(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            _ = new Regex(value, RegexOptions.None, RegexTimeout);
            return null;
        }
        catch (ArgumentException ex)
        {
            return $"This is not a valid regular expression: {ex.Message}";
        }
    }

    /// <summary>A name later steps read as vars.&lt;name&gt;: a letter, then letters, digits and _, up to 64 characters.</summary>
    public static string? Identifier(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        return IsIdentifier(name) ? null : "Use letters, digits and _ only, starting with a letter.";
    }

    public static bool IsIdentifier(string name) =>
        name.Length is > 0 and <= 64 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>A date such as 2025-01-31T10:00:00Z or Tue, 15 Nov 1994 08:12:31 GMT.</summary>
    public static string? Date(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.Length == 0 || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)
            ? null
            : $"\"{text}\" is not a date. Use one like 2025-01-31T10:00:00Z.";
    }

    /// <summary>One or more email addresses, separated by commas, e.g. "Dev Team &lt;dev@localhost&gt;, ops@localhost".</summary>
    public static string? EmailAddresses(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "Enter an email address.";
        }

        return MimeKit.InternetAddressList.TryParse(text, out var parsed) && parsed.Mailboxes.Any()
            ? null
            : $"\"{text}\" is not an email address. Use one like dev@localhost or Dev Team <dev@localhost>, separated by commas.";
    }

    /// <summary>A PEM-encoded RSA public key, as Auth check imports it.</summary>
    public static string? RsaPublicKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Paste the public key, starting with -----BEGIN PUBLIC KEY-----.";
        }

        try
        {
            using var rsa = System.Security.Cryptography.RSA.Create();
            rsa.ImportFromPem(value);
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return "This is not an RSA public key in PEM form. It should start with -----BEGIN PUBLIC KEY-----.";
        }
    }

    /// <summary>The items of a comma separated list, trimmed, without empty ones.</summary>
    public static IReadOnlyList<string> SplitList(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsTokenChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
}
