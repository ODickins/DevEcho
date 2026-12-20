using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class ScribanBodySettings
{
    public string Template { get; set; } = string.Empty;
    public string? ContentType { get; set; } = "application/json";
}

/// <summary>Renders a Scriban template over the request and uses the result as the response body.</summary>
public sealed class ScribanBodyProcessor(ScribanRenderer renderer) : Processor<ScribanBodySettings>
{
    public const string TypeName = "scriban-body";

    public override string Type => TypeName;
    public override string Name => "Scriban body";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Renders a Scriban template and uses it as the response body. Can build on previous.body, so templates chain.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("template", "Body template", ProcessorFieldKinds.Template,
            JsonValue.Create("{\n  \"received\": {{ to_json request.json }},\n  \"id\": \"{{ guid }}\"\n}"),
            "Scriban. Use request.json, request.route, request.query, request.headers, previous.body (output so far), vars."),
        new("contentType", "Content type", ProcessorFieldKinds.Text, JsonValue.Create("application/json"),
            "Leave empty to keep the content type set by an earlier processor."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ScribanBodySettings settings, CancellationToken cancellationToken)
    {
        context.Response.SetBody(renderer.Render(settings.Template, context));
        if (!string.IsNullOrWhiteSpace(settings.ContentType))
        {
            context.Response.ContentType = settings.ContentType.Trim();
        }

        return Task.CompletedTask;
    }
}
