using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Processing.Processors;

public sealed class StaticFileSettings
{
    public string Path { get; set; } = "{{ request.route.rest }}";
    public string? ContentType { get; set; }
    public string NotFound { get; set; } = "404";
}

/// <summary>Serves a fixture file from the mounted fixtures folder (DevEcho:FixturesPath) as the body.</summary>
public sealed class StaticFileProcessor(ScribanRenderer renderer, IOptionsMonitor<DevEchoOptions> options, IHostEnvironment environment)
    : Processor<StaticFileSettings>
{
    public const string TypeName = "static-file";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public override string Type => TypeName;
    public override string Name => "Static file";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Serves a fixture file from a mounted folder as the body.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.ScribanLine("path", "File", "{{ request.route.rest }}",
            "Scriban. A path inside the fixtures folder (DevEcho:FixturesPath; /data/fixtures in Docker), e.g. users/{{ request.route.id }}.json. Upload, see and delete its files below.") with { Required = true },
        Field.Text("contentType", "Content-Type", "", "Empty picks one from the file extension."),
        Field.Select("notFound", "If the file is missing", ["404=Return 404", "error=Fail the step (500)"]),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, StaticFileSettings settings, CancellationToken cancellationToken)
    {
        var root = options.CurrentValue.ResolveFixturesPath(environment.ContentRootPath);
        var relative = renderer.Render(settings.Path, context).Trim().Replace('\\', '/').TrimStart('/');
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
        var rootWithSeparator = root.EndsWith(System.IO.Path.DirectorySeparatorChar) ? root : root + System.IO.Path.DirectorySeparatorChar;
        if (relative.Length == 0 || !full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new ProcessorException($"'{relative}' is not a file inside the fixtures folder.");
        }

        if (!File.Exists(full))
        {
            if (settings.NotFound == "error")
            {
                throw new ProcessorException($"Fixture '{relative}' does not exist in {root}.");
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.SetBody($"{{ \"errorMessage\": \"Fixture not found\", \"file\": {ScribanRenderer.ToJson(relative)} }}");
            context.StepNote = $"{relative} not found";
            return;
        }

        var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
        var contentType = !string.IsNullOrWhiteSpace(settings.ContentType)
            ? settings.ContentType.Trim()
            : ContentTypes.TryGetContentType(full, out var guessed) ? guessed : "application/octet-stream";
        context.Response.SetBody(bytes, contentType);
        context.Response.ContentType ??= contentType;
        context.StepNote = $"{relative}, {bytes.Length:N0} bytes";
    }
}
