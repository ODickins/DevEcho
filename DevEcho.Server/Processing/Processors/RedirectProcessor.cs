namespace DevEcho.Server.Processing.Processors;

public sealed class RedirectSettings
{
    public int Status { get; set; } = 302;
    public string Location { get; set; } = string.Empty;
}

/// <summary>Answers with a redirect to a templated URL. Writes the (empty) body, so it's the branch's body writer.</summary>
public sealed class RedirectProcessor(ScribanRenderer renderer) : Processor<RedirectSettings>
{
    public const string TypeName = "redirect";

    public override string Type => TypeName;
    public override string Name => "Redirect";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Sends the caller somewhere else with a 301, 302, 303, 307 or 308 and a Location header.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("status", "Status", [
            "302=302 Found (temporary)", "301=301 Moved Permanently", "303=303 See Other (follow with GET)",
            "307=307 Temporary Redirect (keep the method)", "308=308 Permanent Redirect (keep the method)",
        ]),
        Field.ScribanLine("location", "Location", "", "Where to send the caller: a full URL or a path. Scriban, e.g. /orders/{{ request.route.id }}.") with { Required = true },
    ];

    protected override Task ExecuteAsync(ProcessorContext context, RedirectSettings settings, CancellationToken cancellationToken)
    {
        var location = renderer.Render(settings.Location, context).Trim();
        if (location.Length == 0)
        {
            throw new ProcessorException($"Location \"{settings.Location.Trim()}\" came out empty for this request, so there's nowhere to redirect to.");
        }

        context.Response.StatusCode = settings.Status is 301 or 302 or 303 or 307 or 308 ? settings.Status : 302;
        context.Response.Headers["Location"] = location;
        context.Response.SetBody((string?)null);
        context.StepNote = $"{context.Response.StatusCode} to {location}";
        return Task.CompletedTask;
    }
}
