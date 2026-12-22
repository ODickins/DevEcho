using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevEcho.Server.Processing.Xml;

namespace DevEcho.Server.History;

/// <summary>
/// Takes secrets out of a recorded request before it's copied somewhere that lasts (a flow, and so its exports). It goes
/// by name ("password", "access_token") and by shape (JWTs, "Bearer ...", private keys, long random strings). It would
/// rather hide too much than too little, but it can't know every secret, so callers also say what was copied.
/// One scrubber per request; not thread safe.
/// </summary>
public sealed class SecretScrubber
{
    public const string Placeholder = "REDACTED";

    /// <summary>Indenting very deep XML would make it many times bigger. JSON has the same limit built in.</summary>
    private const int MaxDepth = 64;

    /// <summary>JSON inside a JSON string inside a form field... is followed this deep, then hidden.</summary>
    private const int MaxNesting = 4;

    /// <summary>A name containing one of these (ignoring case and punctuation) holds a secret.</summary>
    private static readonly string[] SecretWords =
    [
        "password", "passwd", "passphrase", "passcode", "secret", "token", "apikey", "accesskey", "privatekey", "subscriptionkey",
        "sharedkey", "accountkey", "authkey", "signingkey", "encryptionkey", "credential", "authorization", "signature", "session", "cookie", "assertion",
        "samlresponse", "samlrequest", "jwt", "bearer", "csrf", "xsrf", "codeverifier", "cardnumber", "creditcard", "securitycode",
    ];

    /// <summary>Short names that mean a secret only on their own: "pin" is one, "shipping" isn't.</summary>
    private static readonly HashSet<string> SecretNames =
        new(["pwd", "pass", "pin", "otp", "sig", "key", "auth", "sid", "cvv", "cvc", "ssn", "pan", "hmac", "nonce", "totp"], StringComparer.Ordinal);

    // NonBacktracking: recorded text comes from whoever called us, so matching has to stay linear.
    private const RegexOptions Linear = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;

    private static readonly Regex PrivateKey = new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[^-]*(-----END [A-Z ]*PRIVATE KEY-----)?", Linear);
    private static readonly Regex Jwt = new(@"eyJ[A-Za-z0-9_-]{5,}(\.[A-Za-z0-9_-]*)+", Linear);
    private static readonly Regex Scheme = new(@"\b(?<scheme>Bearer|Basic|Digest|Token|ApiKey)\s+[A-Za-z0-9+/=._~:-]{6,}", Linear | RegexOptions.IgnoreCase);
    private static readonly Regex UserInfo = new(@"(?<user>://[^/\s:@?#]*):[^/\s@]+@", Linear);
    private static readonly Regex Label = new(@"(?<name>[A-Za-z0-9_.\[\]-]{2,60})\s?[=:]\s?", Linear);
    private static readonly Regex LongWord = new(@"[A-Za-z0-9_-]{20,}", Linear);

    private static readonly JsonWriterOptions JsonOutput = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly List<string> _hidden = [];

    /// <summary>The names of what was hidden, never the values, in the order they came up.</summary>
    public IReadOnlyList<string> Hidden => _hidden;

    /// <summary>Remembers that something called <paramref name="name"/> was hidden.</summary>
    public void Hide(string name)
    {
        // The name came with the request too, so it is cleaned as well.
        name = CleanText(name, out _);
        name = name.Length > 60 ? name[..59] + "…" : name;
        if (!_hidden.Contains(name, StringComparer.OrdinalIgnoreCase) && _hidden.Count < 50)
        {
            _hidden.Add(name);
        }
    }

    public static bool IsSecretName(string? name)
    {
        var normal = new string((name ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return SecretNames.Contains(normal) || normal.EndsWith("pwd", StringComparison.Ordinal)
            || SecretWords.Any(w => normal.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>A long random-looking string. GUIDs aren't: they are nearly always ids.</summary>
    public static bool LooksRandom(string text)
    {
        if (text.Length < 20 || Guid.TryParseExact(text, "D", out _))
        {
            return false;
        }

        bool upper = false, lower = false, digit = false;
        int run = 0, longest = 0;
        foreach (var c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '+' or '/' or '=' or '.' or '~'))
            {
                return false;
            }

            upper |= char.IsAsciiLetterUpper(c);
            lower |= char.IsAsciiLetterLower(c);
            digit |= char.IsAsciiDigit(c);
            run = char.IsAsciiLetterOrDigit(c) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        // Mixed case and digits, or one long unbroken run of letters and digits (hex, base 32). "my-post-about-2026" is neither.
        return digit && ((upper && lower) || ((upper || lower) && longest >= 20));
    }

    /// <summary>The value of something called <paramref name="name"/>, hidden or cleaned.</summary>
    public string Value(string name, string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        if (IsSecretName(name))
        {
            Hide(name);
            return Placeholder;
        }

        var clean = CleanText(value, out var changed);
        if (changed)
        {
            Hide(name);
        }

        return clean;
    }

    /// <summary>Text with anything shaped like a secret replaced.</summary>
    public static string CleanText(string text, out bool changed) => CleanText(text, 0, out changed);

    private static string CleanText(string text, int depth, out bool changed)
    {
        if (LooksRandom(text))
        {
            changed = true;
            return Placeholder;
        }

        if (text.AsSpan().TrimStart() is ['{' or '[', ..])
        {
            // JSON kept as text: a field in it can be a secret by name alone.
            var inner = new SecretScrubber();
            if (depth >= MaxNesting)
            {
                changed = true;
                return Placeholder;
            }

            if (inner.CleanJson(text, depth + 1) is { } json)
            {
                changed = inner.Hidden.Count > 0;
                return changed ? json : text;
            }
        }

        // A URL inside a URL: its "=" is still encoded, so names can't be told from values until it's decoded.
        if (text.Contains("%3D", StringComparison.OrdinalIgnoreCase))
        {
            CleanText(depth >= MaxNesting ? string.Empty : Uri.UnescapeDataString(text), depth + 1, out var encoded);
            if (encoded || depth >= MaxNesting)
            {
                changed = true;
                return Placeholder;
            }
        }

        var clean = PrivateKey.Replace(text, Placeholder);
        clean = Jwt.Replace(clean, Placeholder);
        clean = Scheme.Replace(clean, m => $"{m.Groups["scheme"].Value} {Placeholder}");
        clean = UserInfo.Replace(clean, m => $"{m.Groups["user"].Value}:{Placeholder}@");
        clean = HideLabelled(clean);
        clean = LongWord.Replace(clean, m => LooksRandom(m.Value) ? Placeholder : m.Value);
        changed = !string.Equals(clean, text, StringComparison.Ordinal);
        return clean;
    }

    /// <summary>
    /// "password=x", "Password: x" and "?token=x" inside text. Only the label is matched, so a harmless one such as
    /// "next=https://...?token=x" doesn't swallow the secret in its value.
    /// </summary>
    private static string HideLabelled(string text)
    {
        var output = new StringBuilder();
        var done = 0;
        foreach (Match label in Label.Matches(text))
        {
            var start = label.Index + label.Length;
            if (label.Index < done || start >= text.Length || !IsSecretName(label.Groups["name"].Value))
            {
                continue;
            }

            int end;
            if (text[start] is '"' or '\'')
            {
                // Without a closing quote, everything that's left may be the secret.
                end = text.IndexOf(text[start], start + 1);
                end = end < 0 ? text.Length : end + 1;
            }
            else
            {
                end = text.AsSpan(start).IndexOfAny(" \t\r\n&;\"'<>") is var length and >= 0 ? start + length : text.Length;
            }

            if (end > start)
            {
                output.Append(text, done, start - done).Append(Placeholder);
                done = end;
            }
        }

        return done == 0 ? text : output.Append(text, done, text.Length - done).ToString();
    }

    /// <summary>JSON with secrets replaced by a value of the same kind; null when it isn't JSON.</summary>
    public string? Json(string text) => CleanJson(text, 0);

    private string? CleanJson(string text, int depth)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output, JsonOutput))
            {
                Write(document.RootElement, null, false);

                void Write(JsonElement node, string? name, bool hide)
                {
                    switch (node.ValueKind)
                    {
                        case JsonValueKind.Object:
                            writer.WriteStartObject();
                            // { "name": "password", "value": "x" }: the name is a value here.
                            var named = node.EnumerateObject().Any(p => IsLabel(p.Name) && p.Value.ValueKind == JsonValueKind.String && IsSecretName(p.Value.GetString()));
                            foreach (var property in node.EnumerateObject())
                            {
                                var key = CleanText(property.Name, depth, out var changed);
                                if (changed)
                                {
                                    Hide(key);
                                }

                                writer.WritePropertyName(key);
                                Write(property.Value, key, hide || changed || IsSecretName(property.Name) || (named && !IsLabel(property.Name)));
                            }

                            writer.WriteEndObject();
                            break;
                        case JsonValueKind.Array:
                            writer.WriteStartArray();
                            foreach (var item in node.EnumerateArray())
                            {
                                Write(item, name, hide);
                            }

                            writer.WriteEndArray();
                            break;
                        case JsonValueKind.String when node.GetString() is { Length: > 0 } value:
                            var clean = hide ? Placeholder : CleanText(value, depth, out hide);
                            if (hide)
                            {
                                Hide(name ?? "body");
                            }

                            writer.WriteStringValue(clean);
                            break;
                        case JsonValueKind.Number when hide:
                            Hide(name ?? "body");
                            writer.WriteNumberValue(0);
                            break;
                        default:
                            // As sent, so 12345678901234567890 and 1.10 stay what they were.
                            writer.WriteRawValue(node.GetRawText());
                            break;
                    }
                }
            }

            return Encoding.UTF8.GetString(output.ToArray());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // Not JSON, too deep, or text that isn't valid Unicode.
        }
    }

    /// <summary>XML with secret elements and attributes hidden, and comments left out; null when it isn't XML, or is nested too deep to write out.</summary>
    public string? Xml(string text)
    {
        XDocument document;
        try
        {
            document = XmlTools.Parse(text);
        }
        catch (XmlException)
        {
            return null;
        }

        var depths = new Dictionary<XElement, int>();
        foreach (var element in document.Descendants())
        {
            var depth = element.Parent is { } parent ? depths[parent] + 1 : 1;
            if (depth > MaxDepth)
            {
                return null;
            }

            depths[element] = depth;
        }

        document.DescendantNodes().Where(n => n is XComment or XProcessingInstruction).ToList().ForEach(n => n.Remove());
        // Parents come before their children, so what an element inherits is already known: no walk back up a deep tree.
        var inherited = new Dictionary<XElement, string>();
        foreach (var element in document.Descendants())
        {
            // <setting name="password" value="x"/>: the name is in an attribute.
            var named = element.Attributes().FirstOrDefault(a => IsLabel(a.Name.LocalName) && IsSecretName(a.Value))?.Value;
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && !IsLabel(a.Name.LocalName)))
            {
                attribute.Value = Value(named ?? attribute.Name.LocalName, attribute.Value);
            }

            var secret = named
                ?? (IsSecretName(element.Name.LocalName) && !IsContainer(element) ? element.Name.LocalName : null)
                ?? (element.Parent is { } owner ? inherited.GetValueOrDefault(owner) : null);
            if (secret is not null)
            {
                inherited[element] = secret;
            }

            foreach (var node in element.Nodes().OfType<XText>().Where(t => !string.IsNullOrWhiteSpace(t.Value)))
            {
                node.Value = Value(secret ?? element.Name.LocalName, node.Value);
            }
        }

        return (document.Declaration is { } declaration ? declaration + "\n" : string.Empty) + document;
    }

    /// <summary>"name" and "key" say what the value beside them is.</summary>
    private static bool IsLabel(string name) => name.Equals("name", StringComparison.OrdinalIgnoreCase) || name.Equals("key", StringComparison.OrdinalIgnoreCase);

    /// <summary>GetSessionRequest or CreateTokenResponse: named after a secret, but only wraps an operation's fields.</summary>
    private static bool IsContainer(XElement element) =>
        element.HasElements && (element.Name.LocalName.EndsWith("Request", StringComparison.Ordinal) || element.Name.LocalName.EndsWith("Response", StringComparison.Ordinal));
}
