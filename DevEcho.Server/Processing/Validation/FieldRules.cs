using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// The checks every processor gets from its <see cref="ProcessorField"/> metadata, before its own validator runs:
/// required, whole numbers in range, select choices, on/off values, text where text goes, header rows,
/// and template / expression syntax. Fields hidden by VisibleWhen are not checked (and not required).
/// </summary>
public static class FieldRules
{
    public static void Apply(SettingsScope scope, IReadOnlyDictionary<string, IReadOnlyList<string>>? legacyOptions = null)
    {
        foreach (var field in scope.Fields)
        {
            if (!scope.IsVisible(field.Key))
            {
                continue;
            }

            var key = field.Key;
            var node = scope.Node(key);
            if (field.Required && scope.IsEmpty(key))
            {
                scope.Error(key, $"{field.Label} is required.");
                continue;
            }

            if (node is null)
            {
                continue;
            }

            switch (field.Kind)
            {
                case ProcessorFieldKinds.Text or ProcessorFieldKinds.Template or ProcessorFieldKinds.Code
                    or ProcessorFieldKinds.LongText or ProcessorFieldKinds.Expression or ProcessorFieldKinds.Password:
                    if (!IsString(node))
                    {
                        scope.Error(key, $"{field.Label} should be text.");
                        break;
                    }

                    if (field.Kind is ProcessorFieldKinds.Text or ProcessorFieldKinds.Template)
                    {
                        scope.Template(key);
                    }
                    else if (field.Kind == ProcessorFieldKinds.Expression)
                    {
                        scope.Expression(key);
                    }
                    else if (field.Kind == ProcessorFieldKinds.Password && !SecretProtector.IsProtected(scope.Text(key)))
                    {
                        scope.Template(key);
                    }

                    break;
                case ProcessorFieldKinds.Number:
                    scope.WholeNumber(key, field.Min, field.Max);
                    break;
                case ProcessorFieldKinds.Switch:
                    if (node is not JsonValue sw || sw.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        scope.Error(key, $"{field.Label} should be on or off.");
                    }

                    break;
                case ProcessorFieldKinds.Select:
                    if (node is not JsonValue || SettingsScope.AsText(node) is null)
                    {
                        scope.Error(key, $"Pick one of the choices for {field.Label}.");
                        break;
                    }

                    var allowed = (field.Options ?? []).Concat(legacyOptions?.GetValueOrDefault(key) ?? []);
                    scope.OneOf(key, allowed);
                    break;
                case ProcessorFieldKinds.Headers:
                    HeaderRows(scope, key, field.Label);
                    break;
                case ProcessorFieldKinds.Rows:
                    if (node is not JsonArray rows)
                    {
                        scope.Error(key, $"{field.Label} should be a list of rows.");
                        break;
                    }

                    for (var i = 0; i < rows.Count; i++)
                    {
                        if (rows[i] is not JsonObject)
                        {
                            scope.Errors.TryAdd($"{scope.PathOf(key)}[{i}]", "Each row should have its own fields. Remove this row and add it again.");
                        }
                    }

                    foreach (var row in scope.Rows(key))
                    {
                        Apply(row, legacyOptions);
                    }

                    break;
                case ProcessorFieldKinds.Flow:
                    if (!Guid.TryParse(scope.Text(key), out _))
                    {
                        scope.Error(key, "Pick the flow again: this isn't one of ours.");
                    }

                    break;
                case ProcessorFieldKinds.File:
                    var id = scope.Text(key);
                    if (!string.IsNullOrWhiteSpace(id) && !Guid.TryParse(id, out _))
                    {
                        scope.Error(key, "Upload the file again: this isn't a stored file.");
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Name/value header rows (the headers field kind): names must be valid header names and appear once,
    /// values are templates; written values can't hold line breaks.
    /// </summary>
    public static void HeaderRows(SettingsScope scope, string key, string label)
    {
        if (scope.Node(key) is not JsonArray rows)
        {
            scope.Error(key, $"{label} should be a list of name and value rows.");
            return;
        }

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows.Count; i++)
        {
            var prefix = $"{scope.PathOf(key)}[{i}]";
            if (rows[i] is not JsonObject row)
            {
                scope.Errors.TryAdd(prefix, "Each header needs a name and a value. Remove this row and add it again.");
                continue;
            }

            var nameNode = row["name"];
            var valueNode = row["value"];
            if (nameNode is not null && !IsString(nameNode))
            {
                scope.Errors.TryAdd($"{prefix}.name", "The header name should be text.");
                continue;
            }

            if (valueNode is not null && !IsString(valueNode))
            {
                scope.Errors.TryAdd($"{prefix}.value", "The header value should be text.");
                continue;
            }

            var name = SettingsScope.AsText(nameNode)?.Trim() ?? string.Empty;
            var value = SettingsScope.AsText(valueNode) ?? string.Empty;
            if (name.Length == 0)
            {
                if (value.Trim().Length > 0)
                {
                    scope.Errors.TryAdd($"{prefix}.name", "Give this header a name, or remove the row.");
                }

                continue;
            }

            if (ValueChecks.IsTemplate(name))
            {
                scope.Errors.TryAdd($"{prefix}.name", "Header names are used as written, so {{ }} isn't filled in here. Write the name out.");
            }
            else if (ValueChecks.HeaderName(name) is { } nameProblem)
            {
                scope.Errors.TryAdd($"{prefix}.name", nameProblem);
            }
            else if (seen.TryGetValue(name, out var first))
            {
                scope.Errors.TryAdd($"{prefix}.name", $"{name} is already set in row {first + 1}. Keep one of them.");
            }
            else
            {
                seen[name] = i;
            }

            if (SecretFields.IsSecret(row))
            {
                continue; // SecretRules checks these: they aren't templates.
            }

            if (ValueChecks.IsTemplate(value))
            {
                if (ValueChecks.Template(value) is { Count: > 0 } problems)
                {
                    scope.Errors.AddRange($"{prefix}.value", problems);
                }
            }
            else if (ValueChecks.HeaderValue(value) is { } valueProblem)
            {
                scope.Errors.TryAdd($"{prefix}.value", valueProblem);
            }
        }
    }

    /// <summary>
    /// Settings the processor couldn't read at all (e.g. text where a number goes): these fail every request with
    /// "Invalid settings", so they're reported on the setting, unless something more specific was already said there.
    /// </summary>
    public static void ReadProblems(SettingsScope scope, IProcessor processor)
    {
        foreach (var (path, _) in processor.ReadProblems(scope.Settings))
        {
            var full = path.Length == 0 ? scope.Prefix + ".type" : scope.PathOf(path);
            if (HasErrorAtOrBelow(scope.Errors, full) || HasErrorAtOrAbove(scope.Errors, full, scope.Prefix))
            {
                continue;
            }

            var topKey = path.Split('.', '[')[0];
            var field = scope.Field(topKey);
            var column = field?.Columns?.FirstOrDefault(c => path.EndsWith("." + c.Key, StringComparison.Ordinal));
            var kind = (column ?? field)?.Kind;
            var message = kind switch
            {
                ProcessorFieldKinds.Number => "Enter a whole number.",
                ProcessorFieldKinds.Switch => "This should be on or off.",
                ProcessorFieldKinds.Select => "Pick one of the choices.",
                ProcessorFieldKinds.Rows or ProcessorFieldKinds.Headers => "This should be a list of rows.",
                null => "We can't read this step's settings. Remove the step and add it again.",
                _ => "This should be text.",
            };
            scope.Errors.TryAdd(full, message);
        }
    }

    private static bool HasErrorAtOrBelow(ValidationErrors errors, string path) =>
        errors.Paths.Any(k => k == path || k.StartsWith(path + ".", StringComparison.Ordinal) || k.StartsWith(path + "[", StringComparison.Ordinal));

    private static bool HasErrorAtOrAbove(ValidationErrors errors, string path, string stop)
    {
        var current = path;
        while (current.Length > stop.Length)
        {
            if (errors.Has(current))
            {
                return true;
            }

            var cut = Math.Max(current.LastIndexOf('.'), current.LastIndexOf('['));
            if (cut <= 0)
            {
                break;
            }

            current = current[..cut];
        }

        return false;
    }

    public static bool IsString(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String;
}
