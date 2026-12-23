using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

/// <summary>Shorthands for building processor settings forms.</summary>
internal static class Field
{
    public static readonly IReadOnlyList<string> HttpMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "QUERY"];

    public static ProcessorField Text(string key, string label, string? value = "", string? help = null, string? visibleWhen = null) =>
        new(key, label, ProcessorFieldKinds.Text, JsonValue.Create(value), help, VisibleWhen: visibleWhen);

    /// <summary>A one-line text field that is run as a Scriban template.</summary>
    public static ProcessorField ScribanLine(string key, string label, string? value = "", string? help = null, string? visibleWhen = null) =>
        Text(key, label, value, help, visibleWhen) with { Scriban = ScribanFields.Line };

    /// <summary>A Scriban body in a table row: shown on one line, but it can hold several.</summary>
    public static ProcessorField ScribanBlock(string key, string label, string? value = "", string? help = null, string? visibleWhen = null) =>
        Text(key, label, value, help, visibleWhen) with { Scriban = ScribanFields.Block };

    public static ProcessorField Template(string key, string label, string value = "", string? help = null, string? visibleWhen = null) =>
        new(key, label, ProcessorFieldKinds.Template, JsonValue.Create(value), help, VisibleWhen: visibleWhen);

    public static ProcessorField Code(string key, string label, string value = "", string? help = null, string? visibleWhen = null) =>
        new(key, label, ProcessorFieldKinds.Code, JsonValue.Create(value), help, VisibleWhen: visibleWhen);

    public static ProcessorField LongText(string key, string label, string value = "", string? help = null) =>
        new(key, label, ProcessorFieldKinds.LongText, JsonValue.Create(value), help);

    /// <summary>A whole number between min and max; the UI and the save check both enforce the range.</summary>
    public static ProcessorField Number(string key, string label, double value, double min, double max, string? help = null, string? visibleWhen = null) =>
        new(key, label, ProcessorFieldKinds.Number, JsonValue.Create(value), help, VisibleWhen: visibleWhen, Min: min, Max: max);

    public static ProcessorField Switch(string key, string label, bool value, string? help = null, string? visibleWhen = null) =>
        new(key, label, ProcessorFieldKinds.Switch, JsonValue.Create(value), help, VisibleWhen: visibleWhen);

    public static ProcessorField Headers(string key, string label, string? help = null, params (string Name, string Value)[] rows) =>
        new(key, label, ProcessorFieldKinds.Headers,
            new JsonArray(rows.Select(r => (JsonNode)new JsonObject { ["name"] = r.Name, ["value"] = r.Value }).ToArray()), help);

    /// <summary>Headers we send to another system: each can be marked secret.</summary>
    public static ProcessorField SentHeaders(string key, string label, string? help = null, params (string Name, string Value)[] rows) =>
        Headers(key, label, help, rows) with { CanBeSecret = true };

    /// <summary>Named secrets the step's templates write as {{ secrets.name }}.</summary>
    public static ProcessorField Secrets(string where) =>
        new(Calls.OutgoingSecrets.FieldKey, "Secret values", ProcessorFieldKinds.Rows, new JsonArray(),
            $"Write {{{{ secrets.name }}}} in {where}. Encrypted when you save, filled in as we send, and never shown again.",
            Columns:
            [
                Text("name", "Name") with { Required = true },
                new ProcessorField("value", "Value", ProcessorFieldKinds.Password),
            ]);

    /// <summary>A select. Options are "value" or "value=Label".</summary>
    public static ProcessorField Select(string key, string label, string[] options, string? help = null, string? visibleWhen = null, string? value = null)
    {
        var values = options.Select(o => o.Split('=', 2)[0]).ToList();
        var labels = options.Select(o => o.Split('=', 2) is [_, var l] ? l : o).ToList();
        return new(key, label, ProcessorFieldKinds.Select, JsonValue.Create(value ?? values[0]), help, values, visibleWhen, OptionLabels: labels);
    }

    public static ProcessorField SaveAs(string value, string help) =>
        Text("saveAs", "Save result as", value, help);

    public static ProcessorField OnFailure() =>
        Select("onFailure", "If it fails", ["continue=Carry on, save the error", "stop=Stop and return 502"]);
}
