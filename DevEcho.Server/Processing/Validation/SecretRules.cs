using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Calls;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// Checks the secrets a step sends to other systems: header rows marked secret and the "secrets" rows. A stored one must
/// have been saved for where the step sends now, and {{ secrets.name }} must name one the step has.
/// </summary>
public static partial class SecretRules
{
    public static void Apply(SettingsScope scope, IProcessor processor, SecretProtector secrets)
    {
        // Our own Inbox only ever gets dots, so a secret saved for the broker can stay there.
        var destination = scope.Value("deliverTo") == "inbox" ? null : processor.SecretDestination(scope.Settings);
        foreach (var field in processor.Fields.Where(f => f.Kind == ProcessorFieldKinds.Headers && scope.IsVisible(f.Key)))
        {
            HeaderRows(scope, field, destination, secrets);
        }

        if (scope.Field(OutgoingSecrets.FieldKey) is { Kind: ProcessorFieldKinds.Rows })
        {
            NamedSecrets(scope, destination, secrets);
        }
    }

    private static void HeaderRows(SettingsScope scope, ProcessorField field, string? destination, SecretProtector secrets)
    {
        if (scope.Node(field.Key) is not JsonArray rows)
        {
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject row)
            {
                continue;
            }

            var path = $"{scope.PathOf(field.Key)}[{i}].value";
            var value = SettingsScope.AsText(row["value"]);
            if (!SecretFields.IsSecret(row))
            {
                if (SecretProtector.IsProtected(value))
                {
                    scope.Errors.TryAdd(path, "This was saved as a secret, so we can't show it. Mark it secret again, or enter a new value.");
                }
            }
            else if (!field.CanBeSecret)
            {
                scope.Errors.TryAdd(path, "Only values we send to other systems can be secret, so we'd keep this one as plain text. Remove the secret mark.");
            }
            else if (string.IsNullOrWhiteSpace(value))
            {
                if (!string.IsNullOrWhiteSpace(SettingsScope.AsText(row["name"])))
                {
                    scope.Errors.TryAdd(path, "Enter the secret value.");
                }
            }
            else if (Stored(value, destination, secrets) is { } problem)
            {
                scope.Errors.TryAdd(path, problem);
            }
            else if (Written(value) is { } plain)
            {
                if (ValueChecks.IsTemplate(plain))
                {
                    scope.Errors.TryAdd(path, "A secret header is used as written, so {{ }} isn't filled in here. "
                        + (scope.Field(OutgoingSecrets.FieldKey) is null
                            ? "Write the whole value out."
                            : "Write the whole value out, or put the secret part in Secret values and use {{ secrets.name }} in a header that isn't marked secret."));
                }
                else if (ValueChecks.HeaderValue(plain) is { } bad)
                {
                    scope.Errors.TryAdd(path, bad);
                }
            }
        }
    }

    private static void NamedSecrets(SettingsScope scope, string? destination, SecretProtector secrets)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in scope.Rows(OutgoingSecrets.FieldKey))
        {
            var name = row.Value("name");
            if (name.Length > 0 && !Name().IsMatch(name))
            {
                row.Error("name", "Use letters, digits and _, starting with a letter, so templates can write it.");
            }
            else if (name.Length > 0 && !names.Add(name))
            {
                row.Error("name", $"There's already a secret named {name}. Give this one another name.");
            }

            if (row.IsEmpty("value"))
            {
                row.Error("value", "Enter the secret value.");
            }
            else if (Stored(row.Text("value"), destination, secrets) is { } problem)
            {
                row.Error("value", problem);
            }
        }

        foreach (var field in scope.Fields.Where(f => scope.IsVisible(f.Key)))
        {
            if (field.Kind == ProcessorFieldKinds.Template || field.Scriban is not null)
            {
                Check(field.Key, scope.Text(field.Key));
            }
            else if (field.Kind == ProcessorFieldKinds.Headers && scope.Node(field.Key) is JsonArray headers)
            {
                for (var i = 0; i < headers.Count; i++)
                {
                    if (headers[i] is JsonObject row && !SecretFields.IsSecret(row))
                    {
                        Check($"{field.Key}[{i}].value", SettingsScope.AsText(row["value"]));
                    }
                }
            }
        }

        void Check(string key, string? template)
        {
            var unknown = Code().Matches(template ?? string.Empty)
                .SelectMany(code => Use().Matches(code.Value))
                .Select(use => use.Groups[1].Value)
                .FirstOrDefault(name => !names.Contains(name));
            if (unknown is not null)
            {
                scope.Error(key, $"There's no secret named {unknown} in Secret values. Add it there, or fix the name.");
            }
        }
    }

    private static string? Stored(string? value, string? destination, SecretProtector secrets) =>
        destination is null ? null : secrets.SentProblem(value, destination);

    /// <summary>A secret as typed: null when it's stored encrypted or an {{ env.NAME }} reference.</summary>
    private static string? Written(string value) =>
        SecretProtector.IsProtected(value) || SecretProtector.IsEnvironmentReference(value) ? null : value;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex Name();

    [GeneratedRegex(@"\{\{.*?\}\}", RegexOptions.Singleline)]
    private static partial Regex Code();

    [GeneratedRegex(@"(?<![\w.])secrets\.([A-Za-z_]\w*)")]
    private static partial Regex Use();
}
