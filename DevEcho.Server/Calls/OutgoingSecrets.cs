using System.Security;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using Scriban.Runtime;

namespace DevEcho.Server.Calls;

/// <summary>A named secret a step's templates use as {{ secrets.name }}.</summary>
public sealed class SecretValueSetting
{
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
}

/// <summary>What a secret is written into, which decides how it's escaped.</summary>
public enum SecretPlace
{
    /// <summary>A header, a key or a name: as it is.</summary>
    Text,
    Url,
    Json,
    Form,
    Xml,
}

/// <summary>
/// The secrets of one step while it runs. Templates never see a secret: {{ secrets.name }} writes a random stand-in, and
/// <see cref="Fill"/> swaps the real value in just before the call goes out. So whatever a template does with it, and
/// whatever we note, record or log on the way, holds the stand-in, which <see cref="Mask"/> turns into dots.
/// </summary>
public sealed class OutgoingSecrets
{
    /// <summary>Stands in for a secret wherever people can read it.</summary>
    public const string Hidden = "••••••";

    /// <summary>The setting that holds a step's named secrets.</summary>
    public const string FieldKey = "secrets";

    /// <summary>Shorter values are left alone in replies: they turn up by chance, and hiding them would change the reply.</summary>
    private const int MinLengthInReplies = 8;

    private static readonly JsonSerializerOptions JsonText = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SecretProtector _protector;
    private readonly string _destination;
    private readonly bool _pretend;
    private readonly string _marker = $"secret_{Guid.NewGuid():N}_";
    private readonly Regex _standIn;
    private readonly List<(string Label, string? Stored)> _secrets = [];

    /// <summary>Every way a secret was written into this call, longest first.</summary>
    private readonly SortedSet<string> _written = new(Comparer<string>.Create((a, b) =>
        a.Length != b.Length ? b.Length.CompareTo(a.Length) : string.CompareOrdinal(a, b)));

    /// <param name="destination">Where the step sends, as its <see cref="IProcessor.SecretDestination"/> says.</param>
    /// <param name="pretend">Nothing leaves, so secrets aren't even decrypted: they come out as dots.</param>
    public OutgoingSecrets(SecretProtector protector, string? destination, IEnumerable<SecretValueSetting?>? named = null, bool pretend = false)
    {
        _protector = protector;
        _destination = destination ?? string.Empty;
        _pretend = pretend;
        _standIn = new Regex(_marker + @"(\d+)_", RegexOptions.CultureInvariant);
        var values = new ScriptObject();
        foreach (var secret in named ?? [])
        {
            if (!string.IsNullOrWhiteSpace(secret?.Name))
            {
                values[secret.Name.Trim()] = Add($"secrets.{secret.Name.Trim()}", secret.Value);
            }
        }

        Globals = new Dictionary<string, object?> { [FieldKey] = values };
    }

    /// <summary>What the step's templates get besides the usual names.</summary>
    public IReadOnlyDictionary<string, object?> Globals { get; }

    /// <summary>A header's value: rendered, or a stand-in when it's marked secret (a secret is used as written, never as a template).</summary>
    public string Header(HeaderSetting header, ScribanRenderer renderer, ProcessorContext context) =>
        header.Secret ? Add($"the {header.Name.Trim()} header", header.Value) : renderer.Render(header.Value, context, Globals);

    public List<KeyValuePair<string, string>> Headers(IEnumerable<HeaderSetting> headers, ScribanRenderer renderer, ProcessorContext context) =>
        headers.Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .Select(h => new KeyValuePair<string, string>(h.Name.Trim(), Header(h, renderer, context)))
            .ToList();

    /// <summary>True when the text has a secret to fill in.</summary>
    public bool In(string? text) => text is not null && _standIn.IsMatch(text);

    /// <summary>Puts the real secrets in. Only for what goes out: never keep, show or log the result.</summary>
    public string Fill(string text, SecretPlace place = SecretPlace.Text)
    {
        if (!text.Contains(_marker, StringComparison.Ordinal))
        {
            return text;
        }

        // The whole URL is one secret: it's already written as a URL.
        if (place == SecretPlace.Url && _standIn.Match(text.Trim()) is { Success: true, Index: 0 } whole && whole.Length == text.Trim().Length)
        {
            place = SecretPlace.Text;
        }

        var query = text.IndexOf('?');
        return _standIn.Replace(text, match =>
        {
            var value = Read(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            var written = place switch
            {
                // A secret can be several path segments, as in Slack's webhook URLs.
                SecretPlace.Url when query < 0 || match.Index < query => string.Join('/', value.Split('/').Select(Uri.EscapeDataString)),
                SecretPlace.Url or SecretPlace.Form => Uri.EscapeDataString(value),
                SecretPlace.Json => JsonSerializer.Serialize(value, JsonText)[1..^1],
                SecretPlace.Xml => SecurityElement.Escape(value),
                _ => value,
            };
            if (!_pretend)
            {
                _written.Add(value);
                _written.Add(written);
                // As the other side may quote it back: in a URL, in JSON, or in JSON it quotes as text in JSON of its own.
                _written.Add(Uri.EscapeDataString(value));
                foreach (var options in new[] { JsonText, JsonSerializerOptions.Default })
                {
                    var once = JsonSerializer.Serialize(value, options)[1..^1];
                    _written.Add(once);
                    _written.Add(JsonSerializer.Serialize(once, options)[1..^1]);
                }
            }

            return written;
        });
    }

    public IEnumerable<KeyValuePair<string, string>> Fill(IEnumerable<KeyValuePair<string, string>> headers) =>
        headers.Select(h => new KeyValuePair<string, string>(h.Key, Fill(h.Value)));

    /// <summary>The text with dots for its secrets, to show or keep.</summary>
    public string Mask(string text) => _standIn.Replace(text, Hidden);

    /// <summary>An error or a note about the call, which may quote what was sent, made fit to show.</summary>
    public string Clean(string text) => Mask(Remove(text, minLength: 1));

    /// <summary>Hides our secrets in what the other side answered, in case it echoes them.</summary>
    public string CleanReply(string text) => Remove(text, MinLengthInReplies);

    public byte[] CleanReply(byte[] body, string? contentType)
    {
        if (body.Length == 0 || _written.Count == 0 || !ResponseData.IsText(contentType))
        {
            return body;
        }

        // Latin-1 keeps every byte as it was, whatever the text's own encoding, and so finds UTF-8 written the same way.
        var latin = System.Text.Encoding.Latin1;
        var text = latin.GetString(body);
        var cleaned = text;
        var hidden = latin.GetString(System.Text.Encoding.UTF8.GetBytes(Hidden));
        foreach (var secret in _written.Where(s => s.Length >= MinLengthInReplies))
        {
            cleaned = cleaned.Replace(latin.GetString(System.Text.Encoding.UTF8.GetBytes(secret)), hidden, StringComparison.Ordinal);
        }

        return ReferenceEquals(cleaned, text) ? body : latin.GetBytes(cleaned);
    }

    public Dictionary<string, string> CleanReply(Dictionary<string, string> headers) =>
        headers.ToDictionary(h => h.Key, h => CleanReply(h.Value), StringComparer.OrdinalIgnoreCase);

    /// <summary>How to escape secrets in a body: by its content type, or by its looks when it has none.</summary>
    public static SecretPlace PlaceInBody(string? contentType, string body)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return body.TrimStart() is ['{' or '[', ..] ? SecretPlace.Json : body.TrimStart() is ['<', ..] ? SecretPlace.Xml : SecretPlace.Text;
        }

        return contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ? SecretPlace.Json
            : contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ? SecretPlace.Form
            : contentType.Contains("xml", StringComparison.OrdinalIgnoreCase) ? SecretPlace.Xml
            : SecretPlace.Text;
    }

    /// <summary>What the template helper shows for a step's secrets: their names, with dots for values. Null when it has none.</summary>
    public static ScriptObject? Samples(JsonObject? settings)
    {
        if (settings?.FirstOrDefault(p => p.Key.Equals(FieldKey, StringComparison.OrdinalIgnoreCase)).Value is not JsonArray rows)
        {
            return null;
        }

        var samples = new ScriptObject();
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (Processing.Validation.SettingsScope.AsText(row["name"])?.Trim() is { Length: > 0 } name)
            {
                samples[name] = Hidden;
            }
        }

        return samples.Count == 0 ? null : samples;
    }

    /// <summary>
    /// The part of a URL that says who gets the request: scheme, host and port. When a template decides that, the whole
    /// template, so any change to it counts as a new destination.
    /// </summary>
    public static string UrlDestination(string? url)
    {
        var text = url?.Trim() ?? string.Empty;
        var start = text.IndexOf("://", StringComparison.Ordinal);
        if (start < 0 || text[..start].ToLowerInvariant() is not ("http" or "https"))
        {
            return text;
        }

        var end = text.IndexOfAny(['/', '\\', '?', '#'], start + 3);
        var origin = end < 0 ? text : text[..end];
        return origin.Contains('{', StringComparison.Ordinal) ? text : origin.ToLowerInvariant();
    }

    private string Add(string label, string? stored)
    {
        _secrets.Add((label, stored));
        return $"{_marker}{_secrets.Count - 1}_";
    }

    private string Read(int index)
    {
        if (_pretend)
        {
            return Hidden;
        }

        var (label, stored) = _secrets[index];
        string? value;
        try
        {
            value = _protector.UnprotectFor(stored, _destination);
        }
        catch (ProcessorException ex)
        {
            throw new ProcessorException($"We didn't send {label}. {ex.Message}");
        }

        return !string.IsNullOrEmpty(value) ? value
            : throw new ProcessorException(SecretProtector.IsEnvironmentReference(stored)
                ? $"We have no value for {label}: set the environment variable {stored!.Trim('{', '}', ' ')["env.".Length..]}."
                : $"We have no value for {label}. Enter it in the step.");
    }

    private string Remove(string text, int minLength)
    {
        foreach (var secret in _written.Where(s => s.Length >= minLength))
        {
            text = text.Replace(secret, Hidden, StringComparison.Ordinal);
        }

        return text;
    }
}
