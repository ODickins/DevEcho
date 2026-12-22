using System.Globalization;
using System.Security.Cryptography;

namespace DevEcho.Server.Processing.Processors;

public sealed class ConditionalResponseSettings
{
    public string Etag { get; set; } = "auto";
    public string? EtagTemplate { get; set; }
    public string? LastModified { get; set; }
    public bool CheckIfMatch { get; set; }
}

/// <summary>
/// Adds ETag / Last-Modified and answers 304 Not Modified when the caller already has this version.
/// Goes after the body writer, so the ETag can be worked out from the body.
/// </summary>
public sealed class ConditionalResponseProcessor(ScribanRenderer renderer) : Processor<ConditionalResponseSettings>
{
    public const string TypeName = "conditional-response";

    public override string Type => TypeName;
    public override string Name => "Conditional response";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Sends ETag and Last-Modified, and answers 304 Not Modified when the caller already has the latest version.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("etag", "ETag", ["auto=Work it out from the body", "template=From a template", "none=Don't send one"],
            "Put this step after the body writer, so the body is ready."),
        Field.ScribanLine("etagTemplate", "ETag value", "", "Scriban, e.g. {{ store.orders[request.route.id].version }}. Quotes are added for you.", "etag=template") with { Required = true },
        Field.ScribanLine("lastModified", "Last-Modified", "", "Optional. A date, or Scriban that renders one, e.g. {{ store.orders[request.route.id].updated }}. Empty sends no header."),
        Field.Switch("checkIfMatch", "Check If-Match on writes (412 when it doesn't match)", false,
            "For PUT, PATCH and DELETE: a caller sending an old ETag gets 412 Precondition Failed, like optimistic locking."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ConditionalResponseSettings settings, CancellationToken cancellationToken)
    {
        var response = context.Response;
        string? etag = settings.Etag switch
        {
            "none" => null,
            "template" => Quote(renderer.Render(settings.EtagTemplate ?? string.Empty, context).Trim()),
            _ => "\"" + Convert.ToHexStringLower(SHA256.HashData(response.GetBodyBytes()))[..16] + "\"",
        };
        if (etag is not null)
        {
            response.Headers["ETag"] = etag;
        }

        DateTimeOffset? lastModified = null;
        if (!string.IsNullOrWhiteSpace(settings.LastModified))
        {
            var text = renderer.Render(settings.LastModified, context).Trim();
            if (text.Length > 0)
            {
                lastModified = DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                    ? parsed
                    : throw new ProcessorException($"Last-Modified \"{text}\" is not a date.");
                response.Headers["Last-Modified"] = lastModified.Value.ToUniversalTime().ToString("R", CultureInfo.InvariantCulture);
            }
        }

        var method = context.Request.Method;
        var headers = context.Request.Headers;
        var isRead = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

        if (!isRead && settings.CheckIfMatch && headers.TryGetValue("if-match", out var ifMatch) && etag is not null && !Matches(ifMatch, etag))
        {
            response.StatusCode = StatusCodes.Status412PreconditionFailed;
            response.ContentType = "application/json; charset=utf-8";
            response.SetBody(ScribanRenderer.ToJson(new Scriban.Runtime.ScriptObject
            {
                ["error"] = "Precondition failed", ["detail"] = $"If-Match {ifMatch} does not match the current ETag {etag}.",
            }));
            context.Stop($"412: If-Match {ifMatch} is not {etag}");
            return Task.CompletedTask;
        }

        if (!isRead)
        {
            context.StepNote = etag is null ? "Sent Last-Modified" : $"ETag {etag}";
            return Task.CompletedTask;
        }

        var notModified = headers.TryGetValue("if-none-match", out var ifNoneMatch)
            ? etag is not null && Matches(ifNoneMatch, etag)
            : lastModified is not null && headers.TryGetValue("if-modified-since", out var since)
                && DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var sinceDate)
                && TruncateToSeconds(lastModified.Value) <= sinceDate;

        if (!notModified)
        {
            context.StepNote = etag is null ? "Sent Last-Modified; the caller has no current copy" : $"ETag {etag}; the caller has no current copy";
            return Task.CompletedTask;
        }

        response.StatusCode = StatusCodes.Status304NotModified;
        response.SetBody((string?)null);
        context.Stop("304 Not Modified: the caller already has this version");
        return Task.CompletedTask;
    }

    private static string? Quote(string value) =>
        value.Length == 0 ? null : value.StartsWith('"') || value.StartsWith("W/\"", StringComparison.Ordinal) ? value : $"\"{value}\"";

    /// <summary>If-None-Match / If-Match hold one or more ETags, or *. Weak and strong forms compare equal here.</summary>
    private static bool Matches(string header, string etag)
    {
        static string Strip(string tag) => tag.Trim().StartsWith("W/", StringComparison.Ordinal) ? tag.Trim()[2..] : tag.Trim();
        return header.Split(',').Any(t => t.Trim() == "*" || Strip(t) == Strip(etag));
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));
}
