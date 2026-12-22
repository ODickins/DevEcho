using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing;

/// <summary>Finds a step's password values: top-level password fields, and password columns in rows fields.</summary>
public static class SecretFields
{
    /// <summary>
    /// Each password value in <paramref name="settings"/>: the object holding it, its key, and a name for it
    /// ("secret", or "users_2_password" for a row's column).
    /// </summary>
    public static IEnumerable<(JsonObject Owner, string Key, string Name)> Find(IProcessor processor, JsonObject settings)
    {
        foreach (var field in processor.Fields)
        {
            if (field.Kind == ProcessorFieldKinds.Password)
            {
                foreach (var key in KeysOf(settings, field.Key))
                {
                    yield return (settings, key, field.Key);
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
                                    yield return (row, key, $"{field.Key}_{i + 1}_{column.Key}");
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    /// <summary>The key as it's written. Steps read their settings whatever the case, so "Password" is a password too.</summary>
    private static List<string> KeysOf(JsonObject owner, string key) =>
        owner.Select(p => p.Key).Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
}
