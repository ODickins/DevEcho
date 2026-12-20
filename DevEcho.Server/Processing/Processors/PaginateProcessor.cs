using System.Collections;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class PaginateSettings
{
    public string Source { get; set; } = string.Empty;
    public string Style { get; set; } = "page";
    public string PageParam { get; set; } = "page";
    public string SizeParam { get; set; } = "size";
    public string OffsetParam { get; set; } = "offset";
    public string LimitParam { get; set; } = "limit";
    public string CursorParam { get; set; } = "cursor";
    public int DefaultSize { get; set; } = 10;
    public int MaxSize { get; set; } = 100;
    public bool LinkHeader { get; set; } = true;
    public string SaveAs { get; set; } = "page";
}

/// <summary>Cuts a list into pages driven by query parameters, and saves the page and its links in vars.</summary>
public sealed class PaginateProcessor(ScribanRenderer renderer) : Processor<PaginateSettings>
{
    public const string TypeName = "paginate";

    public override string Type => TypeName;
    public override string Name => "Paginate";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Returns one page of a list, chosen by query parameters, with next and previous links or a cursor.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("source", "List", ProcessorFieldKinds.Expression, Scriban("vars.items"),
            "A Scriban expression for the whole list, e.g. vars.customers (from Fake data), store.orders or request.json.items.", Required: true),
        Field.Select("style", "Style", ["page=Page number and size (?page=2&size=10)", "offset=Offset and limit (?offset=20&limit=10)", "cursor=Cursor (?cursor=...)"]),
        Field.Text("pageParam", "Page parameter", "page", "Pages count from 1.", "style=page") with { Required = true },
        Field.Text("sizeParam", "Size parameter", "size", visibleWhen: "style=page|cursor") with { Required = true },
        Field.Text("offsetParam", "Offset parameter", "offset", visibleWhen: "style=offset") with { Required = true },
        Field.Text("limitParam", "Limit parameter", "limit", visibleWhen: "style=offset") with { Required = true },
        Field.Text("cursorParam", "Cursor parameter", "cursor", visibleWhen: "style=cursor") with { Required = true },
        Field.Number("defaultSize", "Default page size", 10, 1, 1000),
        Field.Number("maxSize", "Largest page size allowed", 100, 1, 1000),
        Field.Switch("linkHeader", "Add a Link header (first, prev, next, last)", true),
        Field.SaveAs("page", "Read it as vars.<name>: items, page, size, total, total_pages, next, previous, next_cursor. "
            + "Reply with e.g. { \"data\": {{ to_json vars.page.items }}, \"next\": {{ to_json vars.page.next }} }."),
    ];

    private static System.Text.Json.Nodes.JsonNode Scriban(string value) => System.Text.Json.Nodes.JsonValue.Create(value);

    protected override Task ExecuteAsync(ProcessorContext context, PaginateSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Source))
        {
            throw new ProcessorException("List is empty. Set it to an expression for the whole list, e.g. vars.customers.");
        }

        var all = ToList(renderer.Evaluate(settings.Source, context))
            ?? throw new ProcessorException($"List \"{settings.Source.Trim()}\" is not a list for this request.");

        var maxSize = Math.Max(1, settings.MaxSize);
        var query = context.Request.Query;
        int size, offset;
        switch (settings.Style)
        {
            case "offset":
                size = Clamp(Int(query, settings.LimitParam) ?? settings.DefaultSize, 1, maxSize);
                offset = Math.Max(0, Int(query, settings.OffsetParam) ?? 0);
                break;
            case "cursor":
                size = Clamp(Int(query, settings.SizeParam) ?? settings.DefaultSize, 1, maxSize);
                offset = DecodeCursor(First(query, settings.CursorParam));
                break;
            default:
                size = Clamp(Int(query, settings.SizeParam) ?? settings.DefaultSize, 1, maxSize);
                // In long, so ?page=2147483647 can't overflow into a negative offset.
                offset = (int)Math.Min((Math.Max(1L, Int(query, settings.PageParam) ?? 1) - 1) * size, all.Count);
                break;
        }

        var total = all.Count;
        // Past the end is just an empty page; capping it keeps offset + size from overflowing.
        offset = Math.Min(offset, total);
        var items = new ScriptArray(all.Skip(offset).Take(size));
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)size));
        var page = offset / size + 1;
        var hasNext = offset + size < total;
        var hasPrevious = offset > 0;

        string Link(int targetOffset) => settings.Style switch
        {
            "offset" => Url(context, (settings.OffsetParam, targetOffset.ToString(CultureInfo.InvariantCulture)), (settings.LimitParam, size.ToString(CultureInfo.InvariantCulture))),
            "cursor" => Url(context, (settings.CursorParam, targetOffset == 0 ? null : EncodeCursor(targetOffset)), (settings.SizeParam, size.ToString(CultureInfo.InvariantCulture))),
            _ => Url(context, (settings.PageParam, (targetOffset / size + 1).ToString(CultureInfo.InvariantCulture)), (settings.SizeParam, size.ToString(CultureInfo.InvariantCulture))),
        };

        var lastOffset = Math.Max(0, (totalPages - 1) * size);
        var next = hasNext ? Link(offset + size) : null;
        var previous = hasPrevious ? Link(Math.Max(0, offset - size)) : null;
        var result = new ScriptObject
        {
            ["items"] = items,
            ["page"] = page,
            ["size"] = size,
            ["offset"] = offset,
            ["total"] = total,
            ["total_pages"] = totalPages,
            ["has_next"] = hasNext,
            ["has_previous"] = hasPrevious,
            ["next"] = next,
            ["previous"] = previous,
            ["first"] = Link(0),
            ["last"] = Link(lastOffset),
            ["next_cursor"] = hasNext ? EncodeCursor(offset + size) : null,
            ["previous_cursor"] = hasPrevious ? (offset - size <= 0 ? string.Empty : EncodeCursor(offset - size)) : null,
        };
        ProcessorResults.Save(context, settings.SaveAs, result);

        if (settings.LinkHeader)
        {
            var links = new List<string> { $"<{Link(0)}>; rel=\"first\"" };
            if (previous is not null)
            {
                links.Add($"<{previous}>; rel=\"prev\"");
            }

            if (next is not null)
            {
                links.Add($"<{next}>; rel=\"next\"");
            }

            if (settings.Style != "cursor")
            {
                links.Add($"<{Link(lastOffset)}>; rel=\"last\"");
            }

            context.Response.Headers["Link"] = string.Join(", ", links);
        }

        context.StepNote = $"Items {Math.Min(offset + 1, total)}–{Math.Min(offset + size, total)} of {total} (page {page} of {totalPages})";
        return Task.CompletedTask;
    }

    /// <summary>A Scriban list, any other sequence, or JSON text holding a list. Null when it isn't a list.</summary>
    private static List<object?>? ToList(object? value) => value switch
    {
        null => [],
        string text when text.TrimStart().StartsWith('[') => ToList(ScribanRenderer.ParseJson(text)),
        string => null,
        ScriptObject => null,
        IDictionary => null,
        IEnumerable sequence => sequence.Cast<object?>().ToList(),
        _ => null,
    };

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));

    private static string? First(IReadOnlyDictionary<string, string[]> query, string name) =>
        query.FirstOrDefault(q => string.Equals(q.Key, name.Trim(), StringComparison.OrdinalIgnoreCase)).Value is [var first, ..] ? first : null;

    private static int? Int(IReadOnlyDictionary<string, string[]> query, string name) =>
        int.TryParse(First(query, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string EncodeCursor(int offset) =>
        WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("o:" + offset.ToString(CultureInfo.InvariantCulture)));

    private static int DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return 0;
        }

        try
        {
            var text = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(cursor.Trim()));
            if (text.StartsWith("o:", StringComparison.Ordinal) && int.TryParse(text[2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) && offset >= 0)
            {
                return offset;
            }
        }
        catch (FormatException)
        {
        }

        throw new ProcessorException($"Cursor \"{cursor}\" is not one this flow handed out.");
    }

    /// <summary>The request's path and query with some parameters replaced (null removes one).</summary>
    private static string Url(ProcessorContext context, params (string Name, string? Value)[] changes)
    {
        var query = context.Request.Query
            .Where(q => !changes.Any(c => string.Equals(c.Name.Trim(), q.Key, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string?>(q.Key, v)))
            .Concat(changes.Where(c => c.Value is not null).Select(c => new KeyValuePair<string, string?>(c.Name.Trim(), c.Value)));
        return QueryHelpers.AddQueryString(context.Request.Path, query);
    }
}
