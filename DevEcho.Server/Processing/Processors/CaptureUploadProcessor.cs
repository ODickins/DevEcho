using DevEcho.Server.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class CaptureUploadSettings
{
    public string Bucket { get; set; } = "uploads";
    public string What { get; set; } = "files";
    public string? FileName { get; set; }
    public string SaveAs { get; set; } = "uploads";
}

/// <summary>Keeps uploaded files so they can be looked at or downloaded later from the step or the admin API.</summary>
public sealed class CaptureUploadProcessor(
    ScribanRenderer renderer, IDbContextFactory<DevEchoDbContext> dbFactory, TimeProvider time, IOptionsMonitor<DevEchoOptions> options)
    : Processor<CaptureUploadSettings>
{
    public const string TypeName = "capture-upload";

    public override string Type => TypeName;
    public override string Name => "Capture upload";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Keeps uploaded files so you can look at or download them later. They're deleted with history.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("bucket", "Keep in", "uploads", "A name to find them by. The step lists what it kept; steps in other flows can share it.") with { Required = true },
        Field.Select("what", "Keep", ["files=Files from a multipart form (every part with a file name)", "body=The whole request body, as one file"]),
        Field.ScribanLine("fileName", "File name", "{{ request.route.name ?? \"upload\" }}", "Scriban.", "what=body"),
        Field.SaveAs("uploads", "Read it as vars.<name>: a list of { id, file_name, field, content_type, size, url }."),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, CaptureUploadSettings settings, CancellationToken cancellationToken)
    {
        var bucket = settings.Bucket.Trim();
        if (bucket.Length == 0)
        {
            throw new ProcessorException("Keep in is empty. Give the uploads a name to find them by, e.g. uploads.");
        }

        if (bucket.Length > CapturedUploadLimits.BucketLength)
        {
            throw new ProcessorException($"Keep in is longer than {CapturedUploadLimits.BucketLength} characters.");
        }

        var request = context.Request;
        var files = settings.What == "body"
            ? request.BodyBytes.Length == 0 ? [] : [(Field: (string?)null, Name: renderer.Render(settings.FileName ?? "upload", context).Trim(), ContentType: request.ContentType ?? "application/octet-stream", Data: request.BodyBytes)]
            : await ReadFilesAsync(request.ContentType, request.BodyBytes, cancellationToken);

        var now = time.GetUtcNow().UtcDateTime;
        var uploads = files.Select(f => new CapturedUpload
        {
            Id = Guid.CreateVersion7(),
            CapturedAt = now,
            Bucket = bucket,
            FlowId = context.Flow.Id == Guid.Empty ? null : context.Flow.Id,
            FlowName = context.Flow.Name,
            RequestId = request.Id,
            FieldName = f.Field,
            FileName = Truncate(string.IsNullOrWhiteSpace(f.Name) ? "upload" : Path.GetFileName(f.Name), CapturedUploadLimits.FileNameLength),
            ContentType = string.IsNullOrWhiteSpace(f.ContentType) ? "application/octet-stream" : f.ContentType,
            Size = f.Data.LongLength,
            Data = f.Data,
        }).ToList();

        var adminPath = context.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<DevEchoOptions>>().CurrentValue.NormalizedAdminPath;
        var list = new ScriptArray(uploads.Select(u => new ScriptObject
        {
            ["id"] = u.Id.ToString(), ["file_name"] = u.FileName, ["field"] = u.FieldName, ["content_type"] = u.ContentType,
            ["size"] = u.Size, ["url"] = context.Mode == RunMode.Live ? $"{adminPath}/api/uploads/{u.Id}/content" : null,
        }));
        ProcessorResults.Save(context, settings.SaveAs, list);

        if (uploads.Count == 0)
        {
            context.StepNote = settings.What == "body" ? "The request had no body to keep" : "No files in the request (it needs multipart/form-data parts with a file name)";
            return;
        }

        if (context.Mode != RunMode.Live)
        {
            context.StepNote = $"Would keep {Describe(uploads)} in {bucket}; nothing is kept outside real requests";
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.CapturedUploads.AddRange(uploads);
        await db.SaveChangesAsync(cancellationToken);
        var trimmed = await TrimAsync(db, options.CurrentValue.MaxCapturedUploadBytes, cancellationToken);
        context.StepNote = $"Kept {Describe(uploads)} in {bucket}" + (trimmed > 0 ? $"; deleted the {trimmed} oldest captured files to stay within the limit" : "");
    }

    /// <summary>Deletes the oldest captured files until the total is within <paramref name="maxBytes"/>, always keeping the newest.</summary>
    public static async Task<int> TrimAsync(DevEchoDbContext db, long maxBytes, CancellationToken cancellationToken)
    {
        if (maxBytes <= 0)
        {
            return 0;
        }

        var total = await db.CapturedUploads.SumAsync(u => u.Size, cancellationToken);
        if (total <= maxBytes)
        {
            return 0;
        }

        var over = total - maxBytes;
        var oldest = await db.CapturedUploads.OrderBy(u => u.CapturedAt).ThenBy(u => u.Id)
            .Select(u => new { u.Id, u.Size }).Take(1000).ToListAsync(cancellationToken);
        var count = await db.CapturedUploads.CountAsync(cancellationToken);
        var ids = new List<Guid>();
        long freed = 0;
        foreach (var upload in oldest)
        {
            if (freed >= over || ids.Count >= count - 1)
            {
                break;
            }

            ids.Add(upload.Id);
            freed += upload.Size;
        }

        return ids.Count == 0 ? 0 : await db.CapturedUploads.Where(u => ids.Contains(u.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    private static string Describe(List<CapturedUpload> uploads) =>
        uploads.Count == 1 ? $"{uploads[0].FileName} ({uploads[0].Size} bytes)" : $"{uploads.Count} files ({uploads.Sum(u => u.Size)} bytes)";

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private static async Task<List<(string? Field, string Name, string ContentType, byte[] Data)>> ReadFilesAsync(
        string? contentType, byte[] body, CancellationToken cancellationToken)
    {
        var files = new List<(string?, string, string, byte[])>();
        if (contentType is null || !MediaTypeHeaderValue.TryParse(contentType, out var media)
            || !media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return files;
        }

        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrEmpty(boundary))
        {
            return files;
        }

        try
        {
            var reader = new MultipartReader(boundary, new MemoryStream(body));
            while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.IsFileDisposition())
                {
                    continue;
                }

                using var data = new MemoryStream();
                await section.Body.CopyToAsync(data, cancellationToken);
                var name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value ?? "upload";
                files.Add((HeaderUtilities.RemoveQuotes(disposition.Name).Value, name, section.ContentType ?? "application/octet-stream", data.ToArray()));
            }
        }
        catch (IOException ex)
        {
            throw new ProcessorException($"Could not read the multipart body: {ex.Message}");
        }

        return files;
    }
}
