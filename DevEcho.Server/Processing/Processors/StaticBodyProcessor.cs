namespace DevEcho.Server.Processing.Processors;

public sealed class StaticBodySettings
{
    public string ContentType { get; set; } = "application/json";
    public string? Body { get; set; }
}

/// <summary>Sends text exactly as written: no Scriban, so braces and anything else go out untouched.</summary>
public sealed class StaticBodyProcessor : Processor<StaticBodySettings>
{
    public const string TypeName = "static-body";

    public override string Type => TypeName;
    public override string Name => "Static body";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Sends the body exactly as you write it. Nothing is rendered, so {{ }} and other symbols go out untouched.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("contentType", "Content-Type", [
            "application/json=JSON (application/json)",
            "text/plain=Text (text/plain)",
            "text/html=HTML (text/html)",
            "application/xml=XML (application/xml)",
            "text/xml=XML (text/xml)",
            "application/soap+xml=SOAP 1.2 (application/soap+xml)",
            "text/csv=CSV (text/csv)",
            "application/javascript=JavaScript",
            "text/css=CSS",
            "application/x-yaml=YAML",
            "application/graphql-response+json=GraphQL response",
        ]),
        Field.Code("body", "Body", "{\n  \"message\": \"Hello\"\n}", "Sent as written, with no template processing."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, StaticBodySettings settings, CancellationToken cancellationToken)
    {
        var contentType = string.IsNullOrWhiteSpace(settings.ContentType) ? "text/plain" : settings.ContentType.Trim();
        context.Response.ContentType = contentType.Contains("charset", StringComparison.OrdinalIgnoreCase) ? contentType : contentType + "; charset=utf-8";
        context.Response.SetBody(settings.Body ?? string.Empty);
        context.StepNote = $"{(settings.Body ?? string.Empty).Length:N0} characters as written";
        return Task.CompletedTask;
    }
}
