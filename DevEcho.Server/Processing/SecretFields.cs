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
                yield return (settings, field.Key, field.Key);
            }
            else if (field.Kind == ProcessorFieldKinds.Rows && field.Columns is { } columns && settings[field.Key] is JsonArray rows)
            {
                var secretColumns = columns.Where(c => c.Kind == ProcessorFieldKinds.Password).ToList();
                if (secretColumns.Count == 0)
                {
                    continue;
                }

                for (var i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is JsonObject row)
                    {
                        foreach (var column in secretColumns)
                        {
                            yield return (row, column.Key, $"{field.Key}_{i + 1}_{column.Key}");
                        }
                    }
                }
            }
        }
    }
}
