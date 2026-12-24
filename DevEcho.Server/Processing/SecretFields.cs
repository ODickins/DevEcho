using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing;

/// <summary>Finds a step's password values: password fields, password columns in rows fields, and header rows marked secret.</summary>
public static class SecretFields
{
    /// <summary>
    /// Each password value in <paramref name="settings"/>: the object holding it, its key, and a name for it
    /// ("secret", "users_2_password" for a row's column, or "headers_Authorization" for a header).
    /// Sent ones go to another system, so they're encrypted for its address (<see cref="IProcessor.SecretDestination"/>).
    /// </summary>
    public static IEnumerable<(JsonObject Owner, string Key, string Name, bool Sent)> Find(IProcessor processor, JsonObject settings)
    {
        foreach (var field in processor.Fields)
        {
            if (field.Kind == ProcessorFieldKinds.Password)
            {
                foreach (var key in KeysOf(settings, field.Key))
                {
                    yield return (settings, key, field.Key, false);
                }
            }
            else if (field.CanBeSecret)
            {
                foreach (var row in RowsOf(settings, field.Key).Where(IsSecret))
                {
                    foreach (var key in KeysOf(row, "value"))
                    {
                        yield return (row, key, $"{field.Key}_{NameOf(row)}", true);
                    }
                }
            }
            else if (field.Key == Calls.OutgoingSecrets.FieldKey && field.Kind == ProcessorFieldKinds.Rows)
            {
                foreach (var row in RowsOf(settings, field.Key))
                {
                    foreach (var key in KeysOf(row, "value"))
                    {
                        yield return (row, key, $"secret_{NameOf(row)}", true);
                    }
                }
            }
            else if (field.Kind == ProcessorFieldKinds.Rows && field.Columns is { } columns)
            {
                var secretColumns = columns.Where(c => c.Kind == ProcessorFieldKinds.Password).ToList();
                if (secretColumns.Count == 0)
                {
                    continue;
                }

                foreach (var rows in KeysOf(settings, field.Key).Select(key => settings[key]).OfType<JsonArray>())
                {
                    for (var i = 0; i < rows.Count; i++)
                    {
                        if (rows[i] is JsonObject row)
                        {
                            foreach (var column in secretColumns)
                            {
                                foreach (var key in KeysOf(row, column.Key))
                                {
                                    yield return (row, key, $"{field.Key}_{i + 1}_{column.Key}", false);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>True for a header row marked secret.</summary>
    public static bool IsSecret(JsonObject row) => KeysOf(row, "secret").Any(key => row[key]?.GetValueKind() == System.Text.Json.JsonValueKind.True);

    private static IEnumerable<JsonObject> RowsOf(JsonObject settings, string key) =>
        KeysOf(settings, key).Select(k => settings[k]).OfType<JsonArray>().SelectMany(rows => rows.OfType<JsonObject>());

    private static string NameOf(JsonObject row) =>
        KeysOf(row, "name").Select(key => Validation.SettingsScope.AsText(row[key])).FirstOrDefault() ?? string.Empty;

    /// <summary>The key as it's written. Steps read their settings whatever the case, so "Password" is a password too.</summary>
    private static List<string> KeysOf(JsonObject owner, string key) =>
        owner.Select(p => p.Key).Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
}
