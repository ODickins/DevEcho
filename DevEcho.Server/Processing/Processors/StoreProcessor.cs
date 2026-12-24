using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;

namespace DevEcho.Server.Processing.Processors;

public sealed class StoreActionSetting
{
    public string Action { get; set; } = "set";
    public string Field { get; set; } = string.Empty;
    public string? Value { get; set; }
}

public sealed class StoreSettings
{
    public string StoreName { get; set; } = "default";
    public string Scope { get; set; } = "all";
    public string Key { get; set; } = string.Empty;
    public string? ForgetAfter { get; set; } = "01:00:00";
    public List<StoreActionSetting> Actions { get; set; } = [];
}

/// <summary>Keeps values between requests, readable in any template as store.&lt;name&gt;[key].&lt;field&gt;.</summary>
public sealed class StoreProcessor(ScribanRenderer renderer) : Processor<StoreSettings>
{
    public const string TypeName = "store";

    public override string Type => TypeName;
    public override string Name => "Stateful store";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Keeps values between requests, so a mock can remember what happened before.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("storeName", "Store name", "default", "Read it in any template as store.<name>[key].<field>, and in Template conditions.") with { Required = true },
        Field.Select("scope", "Shared with", ["all=All flows", "flow=This flow"]),
        Field.ScribanLine("key", "Key", "", "Which record to change: a fixed name such as counter, or a template such as {{ request.json.id }} for one record per id.") with { Required = true },
        Field.Select("forgetAfter", "Forget after", ["01:00:00=1 hour", "00:10:00=10 minutes", "1.00:00:00=1 day", "7.00:00:00=7 days", "=Never"],
            "Counts from when the record goes quiet: each time this step changes it, the time starts again."),
        new("actions", "Do this", ProcessorFieldKinds.Rows, new JsonArray(),
            "Put this step after the body writer to save response.body or response.json. Values that render as JSON numbers, objects or lists are stored as such.",
            Columns:
            [
                Field.Select("action", "Action", ["set=Set", "increment=Add to", "push=Push to list", "remove=Remove"]),
                Field.Text("field", "Field", ""),
                Field.ScribanLine("value", "Value (Scriban)", ""),
            ]),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, StoreSettings settings, CancellationToken cancellationToken)
    {
        var name = settings.StoreName.Trim();
        if (name.Length == 0)
        {
            throw new ProcessorException("Give the store a name.");
        }

        if (string.IsNullOrWhiteSpace(settings.Key))
        {
            throw new ProcessorException("Key is empty. Set it to a fixed name such as counter, or a template such as {{ request.json.id }}.");
        }

        var key = renderer.Render(settings.Key, context).Trim();
        if (key.Length == 0)
        {
            throw new ProcessorException(
                $"The Key \"{settings.Key.Trim()}\" came out empty for this request, so we don't know which record to change. "
                + "Send a request that has that value, or use a fixed key such as counter.");
        }

        TimeSpan? ttl = null;
        var forever = string.IsNullOrWhiteSpace(settings.ForgetAfter);
        if (!forever && TimeSpan.TryParse(settings.ForgetAfter, CultureInfo.InvariantCulture, out var parsed) && parsed > TimeSpan.Zero)
        {
            ttl = parsed;
        }

        // Render first, so a template error leaves the store untouched.
        var actions = settings.Actions
            .Where(a => !string.IsNullOrWhiteSpace(a.Field))
            .Select(a => (a.Action, Field: a.Field.Trim(), Value: a.Action == "remove" ? null : renderer.Render(a.Value ?? string.Empty, context)))
            .Select(a => (a.Action, a.Field, a.Value, By: a.Action == "increment" ? AddAmount(a.Field, a.Value) : 0))
            .ToList();

        var scope = settings.Scope == "flow" ? context.Flow.Id.ToString() : StoreEntry.AllFlows;
        Action<JsonObject> change = data =>
        {
            foreach (var (action, field, value, by) in actions)
            {
                switch (action)
                {
                    case "increment":
                        var current = data[field] is JsonValue v && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
                        var total = current + by;
                        if (!double.IsFinite(total))
                        {
                            throw new ProcessorException($"Add to {field}: the total is too large to store.");
                        }

                        data[field] = total == Math.Floor(total) && Math.Abs(total) < long.MaxValue ? JsonValue.Create((long)total) : JsonValue.Create(total);
                        break;
                    case "push":
                        if (data[field] is not JsonArray list)
                        {
                            data[field] = list = [];
                        }

                        list.Add(AsJson(value));
                        break;
                    case "remove":
                        data.Remove(field);
                        break;
                    default:
                        data[field] = AsJson(value);
                        break;
                }
            }
        };

        await context.Store.UpdateAsync(scope, name, key, change, ttl, forever, cancellationToken);
        context.StepNote = $"Changed {actions.Count} field(s) in store {name}[{key}]"
            + (context.Store.IsOpen ? ", held in the open transaction" : "");
    }

    /// <summary>How much "Add to" adds: empty means 1, anything else must be a number.</summary>
    private static double AddAmount(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 1;
        }

        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount)
            ? amount
            : throw new ProcessorException($"Add to {field}: \"{value.Trim()}\" is not a number. Use a number such as 1 or -1, or a template that renders one.");
    }

    /// <summary>Problems the editor can catch before saving, keyed by setting path (e.g. "actions[0].field").</summary>
    public static Dictionary<string, string> CheckSettings(JsonObject settings)
    {
        var problems = new Dictionary<string, string>();
        if (settings["actions"] is not JsonArray actions || actions.Count == 0)
        {
            problems["actions"] = "Add at least one thing to do, e.g. Add to a field called count.";
            return problems;
        }

        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not JsonObject row)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(Text(row["field"])))
            {
                problems[$"actions[{i}].field"] = "Name the field to change, e.g. count.";
            }

            var value = Text(row["value"])?.Trim();
            if ((Text(row["action"]) ?? "set") == "increment" && !string.IsNullOrEmpty(value)
                && !value.Contains("{{", StringComparison.Ordinal)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                problems[$"actions[{i}].value"] = "Add to needs a number, e.g. 1 or -1 (or leave it empty to add 1).";
            }
        }

        return problems;
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToString();

    /// <summary>Numbers, true/false, objects and lists are stored as JSON; everything else as text.</summary>
    private static JsonNode? AsJson(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 0 && (trimmed[0] is '{' or '[' or '-' || char.IsDigit(trimmed[0]) || trimmed is "true" or "false"))
        {
            try
            {
                return JsonNode.Parse(trimmed);
            }
            catch (JsonException)
            {
            }
        }

        return JsonValue.Create(value);
    }
}
