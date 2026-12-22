using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class MultipartPartSetting
{
    public string? Name { get; set; }
    public string? ContentType { get; set; } = "application/json";
    public string? FileName { get; set; }
    public string? Body { get; set; }
}

public sealed class MultipartResponseSettings
{
    public string Subtype { get; set; } = "mixed";
    public List<MultipartPartSetting> Parts { get; set; } = [];
    public string? Boundary { get; set; }
}

/// <summary>Builds a multipart body (mixed, form-data, related or alternative) from parts written as templates.</summary>
public sealed class MultipartResponseProcessor(ScribanRenderer renderer) : Processor<MultipartResponseSettings>
{
    public const string TypeName = "multipart-response";

    public override string Type => TypeName;
    public override string Name => "Multipart response";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Builds a multipart body (mixed, form-data, related or alternative) from parts you write as templates.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("subtype", "Kind", ["mixed=multipart/mixed", "form-data=multipart/form-data", "related=multipart/related", "alternative=multipart/alternative"]),
        new ProcessorField("parts", "Parts", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["name"] = "metadata", ["contentType"] = "application/json", ["fileName"] = "", ["body"] = "{ \"id\": \"{{ guid }}\" }" },
                new JsonObject { ["name"] = "file", ["contentType"] = "text/plain", ["fileName"] = "notes.txt", ["body"] = "Hello" }),
            "Bodies are Scriban. Name is the form field for form-data and the Content-ID otherwise. File name adds a Content-Disposition with filename.",
            Columns:
            [
                Field.Text("name", "Name", ""),
                Field.Text("contentType", "Content-Type", "application/json"),
                Field.Text("fileName", "File name", ""),
                Field.ScribanBlock("body", "Body (Scriban)", ""),
            ]) with { Required = true },
        Field.Text("boundary", "Boundary", "", "Empty: we make a random one."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, MultipartResponseSettings settings, CancellationToken cancellationToken)
    {
        if (settings.Parts.Count == 0)
        {
            throw new ProcessorException("Add at least one part.");
        }

        var boundary = string.IsNullOrWhiteSpace(settings.Boundary)
            ? "devecho-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()
            : settings.Boundary.Trim();
        var subtype = settings.Subtype is "form-data" or "related" or "alternative" ? settings.Subtype : "mixed";
        var builder = new StringBuilder();
        for (var i = 0; i < settings.Parts.Count; i++)
        {
            var part = settings.Parts[i];
            var name = part.Name?.Trim();
            var fileName = part.FileName?.Trim();
            builder.Append("--").Append(boundary).Append("\r\n");
            if (subtype == "form-data")
            {
                builder.Append("Content-Disposition: form-data; name=\"").Append(Quote(string.IsNullOrEmpty(name) ? $"part{i + 1}" : name)).Append('"');
                if (!string.IsNullOrEmpty(fileName))
                {
                    builder.Append("; filename=\"").Append(Quote(fileName)).Append('"');
                }

                builder.Append("\r\n");
            }
            else
            {
                if (!string.IsNullOrEmpty(name))
                {
                    builder.Append("Content-ID: <").Append(name).Append(">\r\n");
                }

                if (!string.IsNullOrEmpty(fileName))
                {
                    builder.Append("Content-Disposition: attachment; filename=\"").Append(Quote(fileName)).Append("\"\r\n");
                }
            }

            if (!string.IsNullOrWhiteSpace(part.ContentType))
            {
                builder.Append("Content-Type: ").Append(part.ContentType.Trim()).Append("\r\n");
            }

            builder.Append("\r\n").Append(renderer.Render(part.Body ?? string.Empty, context)).Append("\r\n");
        }

        builder.Append("--").Append(boundary).Append("--\r\n");
        context.Response.ContentType = $"multipart/{subtype}; boundary=\"{boundary}\"";
        context.Response.SetBody(builder.ToString());
        context.StepNote = $"{settings.Parts.Count} part(s), multipart/{subtype}";
        return Task.CompletedTask;
    }

    private static string Quote(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
}
