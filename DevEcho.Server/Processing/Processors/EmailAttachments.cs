using System.Text.Json;
using MimeKit;

namespace DevEcho.Server.Processing.Processors;

/// <summary>
/// Reads the Send email step's rendered attachment list: a JSON array of objects with a file name and base64 content.
/// Property names are matched ignoring case, "_" and "-", so the lists that SendGrid (filename, content, type,
/// disposition, content_id), Postmark (Name, Content, ContentType, ContentID), Resend (filename, content, content_type)
/// Brevo (name, content) and SES v2 (FileName, RawContent, ContentType, ContentDisposition, ContentId) take can be passed straight through.
/// </summary>
public static class EmailAttachments
{
    /// <summary>The most we attach to one message, decoded. SendGrid and SES allow about 30 and 40 MB.</summary>
    public const int MaxTotalBytes = 40 * 1024 * 1024;

    public sealed record Attachment(string FileName, byte[] Content, ContentType ContentType, bool Inline, string? ContentId);

    private static readonly string[] NameKeys = ["filename", "name"];
    private static readonly string[] ContentKeys = ["content", "rawcontent", "data", "base64"];
    private static readonly string[] TypeKeys = ["type", "contenttype", "mimetype"];
    private static readonly string[] DispositionKeys = ["disposition", "contentdisposition"];
    private static readonly string[] IdKeys = ["contentid", "cid"];

    public static IReadOnlyList<Attachment> Parse(string rendered)
    {
        var text = rendered.Trim();
        if (text.Length == 0 || text == "null")
        {
            return [];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new ProcessorException($"Attachments must render a JSON array of files: {ex.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind == JsonValueKind.Null)
            {
                return [];
            }

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new ProcessorException("Attachments must render a JSON array of files, such as [{ \"filename\": \"a.txt\", \"content\": \"<base64>\" }].");
            }

            var list = new List<Attachment>();
            var total = 0L;
            var index = 0;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new ProcessorException($"Attachment {index} is not an object with a file name and content.");
                }

                var name = Find(item, NameKeys);
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new ProcessorException($"Attachment {index} has no file name (filename or name).");
                }

                var content = Find(item, ContentKeys) ?? string.Empty;
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(content.Trim());
                }
                catch (FormatException)
                {
                    throw new ProcessorException($"Attachment {index} ({name}) has content that isn't base64.");
                }

                total += bytes.Length;
                if (total > MaxTotalBytes)
                {
                    throw new ProcessorException($"Attachments add up to more than {MaxTotalBytes / (1024 * 1024)} MB.");
                }

                var type = Find(item, TypeKeys);
                if (string.IsNullOrWhiteSpace(type) || !ContentType.TryParse(type.Trim(), out var contentType))
                {
                    contentType = ContentType.Parse(MimeTypes.GetMimeType(name));
                }

                var contentId = Find(item, IdKeys);
                var inline = string.Equals(Find(item, DispositionKeys), "inline", StringComparison.OrdinalIgnoreCase);
                list.Add(new Attachment(name.Trim(), bytes, contentType, inline, string.IsNullOrWhiteSpace(contentId) ? null : contentId.Trim()));
            }

            return list;
        }
    }

    /// <summary>The first string property whose name, without case, "_" or "-", is one of the keys.</summary>
    private static string? Find(JsonElement item, string[] keys)
    {
        foreach (var property in item.EnumerateObject())
        {
            var key = property.Name.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
            if (keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }
}
