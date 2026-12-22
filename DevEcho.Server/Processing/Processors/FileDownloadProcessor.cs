using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;

namespace DevEcho.Server.Processing.Processors;

public sealed class FileDownloadSettings
{
    public Guid? FileId { get; set; }
    public string? FileName { get; set; }
    public string Disposition { get; set; } = "attachment";
    public string? ContentType { get; set; }
}

/// <summary>Sends an uploaded file as the response body.</summary>
public sealed class FileDownloadProcessor(ScribanRenderer renderer, FileStore files) : Processor<FileDownloadSettings>
{
    public const string TypeName = "file-download";

    public override string Type => TypeName;
    public override string Name => "File download";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Sends a stored file, such as a PDF or image, as the response body.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("fileId", "File", ProcessorFieldKinds.File, null,
            "Writes the file as the response body and sets Content-Type, Content-Length and Content-Disposition. A header set in Response setup wins over these.", Required: true),
        Field.Select("disposition", "Send as", ["attachment=Attachment", "inline=Inline"]),
        Field.ScribanLine("fileName", "Download file name", "", "Scriban allowed. Empty uses the uploaded file's name."),
        Field.Text("contentType", "Content-Type", "", "Empty uses the uploaded file's type."),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, FileDownloadSettings settings, CancellationToken cancellationToken)
    {
        if (settings.FileId is not { } id || id == Guid.Empty)
        {
            throw new ProcessorException("No file has been uploaded for this File download.");
        }

        var file = await files.GetAsync(id, cancellationToken)
            ?? throw new ProcessorException("The uploaded file no longer exists. Upload it again.");

        var contentType = string.IsNullOrWhiteSpace(settings.ContentType) ? file.ContentType : settings.ContentType.Trim();
        var fileName = string.IsNullOrWhiteSpace(settings.FileName) ? file.FileName : renderer.Render(settings.FileName, context).Trim();
        if (fileName.Length == 0)
        {
            fileName = file.FileName;
        }

        context.Response.SetBody(file.Data, contentType);
        context.Response.ContentType ??= contentType;
        if (!context.Response.Headers.ContainsKey("Content-Disposition"))
        {
            var disposition = new ContentDispositionHeaderValue(settings.Disposition == "inline" ? "inline" : "attachment");
            disposition.FileNameStar = fileName;
            disposition.FileName = "\"" + new string(fileName.Select(c => c is >= ' ' and <= '~' and not '"' ? c : '_').ToArray()) + "\"";
            context.Response.Headers["Content-Disposition"] = disposition.ToString();
        }

        context.StepNote = $"{file.FileName}, {file.Size:N0} bytes";
    }
}
