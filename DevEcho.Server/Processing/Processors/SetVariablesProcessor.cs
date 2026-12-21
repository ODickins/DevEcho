using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class VariableSetting
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class SetVariablesSettings
{
    public List<VariableSetting> Variables { get; set; } = [];
}

/// <summary>Works out values once and keeps them in vars for later steps. Never writes the body.</summary>
public sealed class SetVariablesProcessor(ScribanRenderer renderer) : Processor<SetVariablesSettings>
{
    public const string TypeName = "set-variables";

    public override string Type => TypeName;
    public override string Name => "Set variables";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Works out values once and keeps them in vars for later steps.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("variables", "Variables", ProcessorFieldKinds.Rows,
            new JsonArray(new JsonObject { ["name"] = "id", ["value"] = "\"msg_\" + (guid | string.slice 0 8)" }),
            "Each value is a Scriban expression, written without the double braces. Later steps read them as vars.<name>; later rows can use earlier ones.",
            Columns:
            [
                Field.Text("name", "Name", ""),
                new("value", "Value (expression)", ProcessorFieldKinds.Expression, JsonValue.Create("")),
            ]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SetVariablesSettings settings, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        foreach (var variable in settings.Variables)
        {
            var name = variable.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            context.Variables[name] = string.IsNullOrWhiteSpace(variable.Value) ? null : renderer.Evaluate(variable.Value, context);
            names.Add(name);
        }

        context.StepNote = names.Count == 0 ? "No variables" : "Set " + string.Join(", ", names.Select(n => "vars." + n));
        return Task.CompletedTask;
    }
}
