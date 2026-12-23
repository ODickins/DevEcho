using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class HeaderSetting
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;

    /// <summary>Stored encrypted, used as written and never shown again. Only for headers we send to other systems.</summary>
    public bool Secret { get; set; }
}

public sealed class ResponseSetupSettings
{
    /// <summary>200 to 599 (1xx codes are interim answers a server can't end a request with). Null keeps the current code. Older flows saved it as text ("200"), which still reads.</summary>
    public int? StatusCode { get; set; } = 200;

    /// <summary>Header values are Scriban templates. A value that renders empty removes the header.</summary>
    public List<HeaderSetting> Headers { get; set; } = [];
}

/// <summary>Sets the response status code and headers, each of which can be a Scriban template.</summary>
public sealed class ResponseSetupProcessor(ScribanRenderer renderer) : Processor<ResponseSetupSettings>
{
    public const string TypeName = "response-setup";

    public override string Type => TypeName;
    public override string Name => "Response setup";
    public override string Category => ProcessorCategories.Setup;
    public override string Description => "Sets the status code and headers. Header values are Scriban templates, so they can depend on the request.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Number("statusCode", "Status code", 200, 200, 599,
            "To answer differently depending on the request, add a branch with conditions."),
        new("headers", "Headers", ProcessorFieldKinds.Headers, new JsonArray(),
            "Values are templates. A value that renders empty removes the header."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ResponseSetupSettings settings, CancellationToken cancellationToken)
    {
        if (settings.StatusCode is { } status)
        {
            if (status is < 200 or > 599)
            {
                throw new ProcessorException(status is >= 100 and < 200
                    ? $"Status code {status} is an interim (1xx) code; a request can't end with one. Use 200 to 599."
                    : $"Status code {status} is not between 200 and 599.");
            }

            context.Response.StatusCode = status;
        }

        foreach (var header in settings.Headers)
        {
            var name = header.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            var value = renderer.Render(header.Value, context).Trim();
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.ContentType = value.Length == 0 ? null : value;
            }
            else if (value.Length == 0)
            {
                context.Response.Headers.Remove(name);
            }
            else
            {
                context.Response.Headers[name] = value;
            }
        }

        return Task.CompletedTask;
    }
}
