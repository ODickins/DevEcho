using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class CallFlowSettings
{
    /// <summary>The called flow's id, so renaming it or changing its path keeps the link. Files name it by method and path instead ("flow").</summary>
    public string? FlowId { get; set; }

    /// <summary>Set in vars before the called flow picks its branch.</summary>
    public List<VariableSetting> Values { get; set; } = [];

    /// <summary>Leave out the status code of the called flow's Response setup.</summary>
    public bool KeepStatus { get; set; }
}

/// <summary>
/// Runs another flow's steps in the middle of this branch, so steps such as an auth check live in one place. This only says
/// which flow; <see cref="DevEcho.Server.Echo.FlowRunner"/> steps through it.
/// </summary>
public sealed class CallFlowProcessor(ScribanRenderer renderer) : Processor<CallFlowSettings>
{
    public const string TypeName = "call-flow";

    /// <summary>How many flows deep calls can go: a flow, the one it calls, the one that one calls, and so on.</summary>
    public const int MaxDepth = 5;

    /// <summary>Most calls one request can make, across all its flows. Without it, a few flows calling each other many times add up to millions of steps.</summary>
    public const int MaxCalls = 50;

    public override string Type => TypeName;
    public override string Name => "Call flow";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Runs another flow's steps here, so steps you use in many flows, such as an auth check or an error body, live in one place.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("flowId", "Flow to call", ProcessorFieldKinds.Flow, null,
            "The first of its branches whose conditions pass runs with this request. If that branch writes a body, stops, or sets a status of 400 or above, "
            + "its answer goes out and our later steps are skipped. Otherwise we carry on with our own status. It runs even when it's switched off, "
            + "so switch it off if it should only answer through this step.",
            Required: true),
        new("values", "Values to pass", ProcessorFieldKinds.Rows, new JsonArray(),
            "Set in vars before the flow runs. Each value is a Scriban expression, written without the double braces. What the flow saves in vars is there for our later steps too.",
            Columns:
            [
                Field.Text("name", "Name", ""),
                new("value", "Value (expression)", ProcessorFieldKinds.Expression, JsonValue.Create("")),
            ]),
        Field.Switch("keepStatus", "Keep our status code", false,
            "On: the status in the called flow's Response setup is ignored, so one error body can go with a 404 here and a 409 there."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, CallFlowSettings settings, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(settings.FlowId, out var id))
        {
            throw new ProcessorException("Pick the flow to call.");
        }

        foreach (var value in settings.Values)
        {
            if (value.Name.Trim() is { Length: > 0 } name)
            {
                context.Variables[name] = string.IsNullOrWhiteSpace(value.Value) ? null : renderer.Evaluate(value.Value, context);
            }
        }

        context.Call = new FlowCallRequest(id, settings.KeepStatus);
        return Task.CompletedTask;
    }
}
