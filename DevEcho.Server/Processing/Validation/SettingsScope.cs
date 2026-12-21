using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// One processor step's settings (or one row of a rows field) being checked. Knows the path prefix, so rules
/// only name the setting ("url") and the error lands under <c>branches[0].processors[2].url</c>.
/// The first problem found for a setting wins: the generic checks run first, so a processor's own rules
/// don't pile a second message on a field that is already wrong.
/// </summary>
public sealed class SettingsScope
{
    /// <param name="defaults">What the processor uses for a missing setting (its settings class defaults); falls back to the fields' defaults.</param>
    public SettingsScope(JsonObject settings, string prefix, IReadOnlyList<ProcessorField> fields, ValidationErrors errors, JsonObject? defaults = null)
    {
        Settings = settings;
        Defaults = defaults;
        Prefix = prefix;
        Fields = fields;
        Errors = errors;
    }

    public JsonObject Settings { get; }

    public JsonObject? Defaults { get; }

    /// <summary>Path of the step or row, e.g. branches[0].processors[2] or branches[0].processors[2].actions[1].</summary>
    public string Prefix { get; }

    public IReadOnlyList<ProcessorField> Fields { get; }

    public ValidationErrors Errors { get; }

    public string PathOf(string key) => $"{Prefix}.{key}";

    public ProcessorField? Field(string key) => Fields.FirstOrDefault(f => f.Key == key);

    public string Label(string key) => Field(key)?.Label ?? key;

    public JsonNode? Node(string key) => Settings[key];

    public bool HasError(string key) => Errors.Has(PathOf(key));

    /// <summary>Reports a problem with a setting, unless it already has one.</summary>
    public void Error(string key, string message) => Errors.TryAdd(PathOf(key), message);

    /// <summary>The setting as stored, or what the processor uses when it's missing.</summary>
    public JsonNode? Effective(string key) =>
        Settings.ContainsKey(key) ? Settings[key]
        : Defaults is not null ? Defaults[key]
        : Field(key)?.Default;

    /// <summary>The setting as text: a string as is, a number or true/false as written; the default when missing; null when there is neither.</summary>
    public string? Text(string key) => AsText(Effective(key));

    /// <summary>Like <see cref="Text"/>, trimmed, with null as "".</summary>
    public string Value(string key) => Text(key)?.Trim() ?? string.Empty;

    /// <summary>The value the processor will use (stored, or its default when missing) is null, blank text or an empty list.</summary>
    public bool IsEmpty(string key) => IsEmptyNode(Effective(key));

    /// <summary>The setting's value is a Scriban template (holds {{), so it's only known per request.</summary>
    public bool IsTemplate(string key) => ValueChecks.IsTemplate(Text(key));

    public bool Bool(string key) => Text(key) == "true";

    public double? Number(string key) => ValueChecks.ReadNumber(Effective(key));

    /// <summary>Whether the UI shows the field: a field with VisibleWhen is hidden (and not checked) when its condition doesn't hold.</summary>
    public bool IsVisible(string key) => IsVisible(key, 0);

    private bool IsVisible(string key, int depth) =>
        Field(key)?.VisibleWhen is not { } rule || (depth < 8 && Matches(rule, depth + 1));

    /// <summary>True when a VisibleWhen-style rule holds, e.g. "deliverTo=smtp&amp;auth=true" or "mode=jsonSchema|openApi".</summary>
    public bool Matches(string rule) => Matches(rule, 0);

    /// <remarks>A condition on a hidden field doesn't hold: "secret" shows when signing=hs256, and signing only shows for JWT.</remarks>
    private bool Matches(string rule, int depth)
    {
        foreach (var condition in rule.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = condition.Split('=', 2);
            var key = parts[0].Trim();
            var allowed = parts.Length == 2 ? parts[1].Split('|') : ["true"];
            var current = Text(key) ?? string.Empty;
            if (!allowed.Contains(current, StringComparer.Ordinal) || !IsVisible(key, depth))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The setting must have a value.</summary>
    public bool Required(string key, string? message = null)
    {
        if (!IsEmpty(key))
        {
            return true;
        }

        Error(key, message ?? $"{Label(key)} is required.");
        return false;
    }

    public void WholeNumber(string key, double? min, double? max, string? message = null)
    {
        if (!Settings.ContainsKey(key) || Settings[key] is null)
        {
            return;
        }

        if (ValueChecks.WholeNumber(Settings[key], min, max) is { } problem)
        {
            Error(key, message ?? problem);
        }
    }

    /// <summary>The value must be one of these. Empty passes: the processor then uses its default.</summary>
    public void OneOf(string key, IEnumerable<string> allowed, string? message = null)
    {
        var value = Text(key);
        if (string.IsNullOrEmpty(value) || allowed.Contains(value, StringComparer.Ordinal))
        {
            return;
        }

        Error(key, message ?? $"\"{value}\" is not one of the choices for {Label(key)}. Pick one from the list.");
    }

    /// <summary>The setting is used exactly as written, so {{ }} would be sent as is rather than filled in.</summary>
    public bool Literal(string key)
    {
        if (!IsTemplate(key))
        {
            return true;
        }

        Error(key, $"{Label(key)} is used exactly as written, so {{{{ }}}} isn't filled in here. Write the value out.");
        return false;
    }

    /// <summary>Runs a check on the written value. Skips empty values (see <see cref="Required"/>) and templates (compile-checked instead).</summary>
    public void Check(string key, Func<string, string?> check)
    {
        var value = Text(key);
        if (string.IsNullOrWhiteSpace(value) || ValueChecks.IsTemplate(value))
        {
            return;
        }

        if (check(value) is { } problem)
        {
            Error(key, problem);
        }
    }

    public void HttpUrl(string key) => Check(key, ValueChecks.HttpUrl);

    public void HostName(string key, bool allowPort = false) => Check(key, v => ValueChecks.HostName(v, allowPort));

    public void HeaderName(string key)
    {
        if (Literal(key))
        {
            Check(key, ValueChecks.HeaderName);
        }
    }

    public void HeaderNameList(string key, bool allowStar = false)
    {
        if (Literal(key))
        {
            Check(key, v => ValueChecks.HeaderNameList(v, allowStar));
        }
    }

    public void HeaderValue(string key) => Check(key, ValueChecks.HeaderValue);

    /// <summary>A content type used as written (not a template).</summary>
    public void MediaType(string key)
    {
        if (Literal(key))
        {
            Check(key, ValueChecks.MediaType);
        }
    }

    public void Json(string key) => Check(key, ValueChecks.Json);

    public void JsonSchema(string key) => Check(key, ValueChecks.JsonSchema);

    public void OpenApi(string key) => Check(key, ValueChecks.OpenApi);

    public void Regex(string key) => Check(key, ValueChecks.Regex);

    public void Date(string key) => Check(key, ValueChecks.Date);

    public void Identifier(string key)
    {
        if (!IsEmpty(key))
        {
            Check(key, ValueChecks.Identifier);
        }
    }

    public void MaxLength(string key, int max)
    {
        if (Value(key).Length > max)
        {
            Error(key, $"Keep {Label(key)} to {max} characters or fewer.");
        }
    }

    /// <summary>Compile-checks a Scriban template setting.</summary>
    public void Template(string key)
    {
        var value = Text(key);
        if (ValueChecks.IsTemplate(value) && ValueChecks.Template(value) is { Count: > 0 } problems && !HasError(key))
        {
            Errors.AddRange(PathOf(key), problems);
        }
    }

    /// <summary>Compile-checks a Scriban expression setting (written without braces).</summary>
    public void Expression(string key)
    {
        if (ValueChecks.Expression(Text(key)) is { Count: > 0 } problems && !HasError(key))
        {
            Errors.AddRange(PathOf(key), problems);
        }
    }

    /// <summary>When both are numbers, <paramref name="lowKey"/> must not be more than <paramref name="highKey"/>.</summary>
    public void NotMoreThan(string lowKey, string highKey, string message)
    {
        if (Number(lowKey) is { } low && Number(highKey) is { } high && low > high && !HasError(lowKey) && !HasError(highKey))
        {
            Error(lowKey, message);
        }
    }

    /// <summary>The rows of a rows field, each as its own scope (path key[i]) with the field's columns.</summary>
    public IReadOnlyList<SettingsScope> Rows(string key)
    {
        if (Settings[key] is not JsonArray rows)
        {
            return [];
        }

        var columns = Field(key)?.Columns ?? [];
        var list = new List<SettingsScope>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is JsonObject row)
            {
                // A missing cell reads as null when the step runs, so rows don't fall back to the columns' defaults.
                list.Add(new SettingsScope(row, $"{PathOf(key)}[{i}]", columns, Errors, new JsonObject()));
            }
        }

        return list;
    }

    /// <summary>Each non-empty value of a column must appear once. Later duplicates get the message.</summary>
    public void UniqueInRows(string rowsKey, string column, Func<string, string> message, bool ignoreCase = false)
    {
        var seen = new HashSet<string>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var row in Rows(rowsKey))
        {
            var value = row.Value(column);
            if (value.Length > 0 && !seen.Add(value))
            {
                row.Error(column, message(value));
            }
        }
    }

    public static string? AsText(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.GetValueKind() is JsonValueKind.True => "true",
        JsonValue v when v.GetValueKind() is JsonValueKind.False => "false",
        JsonValue v when v.GetValueKind() is JsonValueKind.Number => v.ToJsonString(),
        _ => null,
    };

    internal static bool IsEmptyNode(JsonNode? node) => node switch
    {
        null => true,
        JsonArray array => array.Count == 0,
        JsonValue value when value.TryGetValue<string>(out var text) => string.IsNullOrWhiteSpace(text),
        _ => false,
    };

    internal static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);
}
