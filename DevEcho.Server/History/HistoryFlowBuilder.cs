using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.OpenApi;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Processing.Validation;
using DevEcho.Server.Processing.Xml;
using Microsoft.AspNetCore.WebUtilities;

namespace DevEcho.Server.History;

/// <summary>What a flow made from a recorded request should look like.</summary>
/// <param name="AnyId">Match any id where the path had one: /orders/{id} rather than /orders/42.</param>
/// <param name="CopyAnswer">Answer with the recorded status, content type and body, when a flow gave one we can copy.</param>
public sealed record HistoryFlowChoices(bool AnyId, bool CopyAnswer);

/// <summary>A flow made from a recorded request, and what was changed on the way.</summary>
/// <param name="HasIds">The path has something that looks like an id.</param>
/// <param name="CanCopyAnswer">The recorded answer came from a flow and can be sent again as it is.</param>
/// <param name="HiddenInRequest">Names of what was taken out of the path and the example request. Never the values.</param>
/// <param name="SecretsInAnswer">Names in the copied answer that look like secrets. The answer is copied as it was.</param>
/// <param name="ExampleNote">Why (part of) the request isn't in the example, or null.</param>
public sealed record HistoryFlowDraft(
    FlowInput Flow,
    bool HasIds,
    bool CanCopyAnswer,
    IReadOnlyList<string> HiddenInRequest,
    IReadOnlyList<string> SecretsInAnswer,
    string? ExampleNote);

/// <summary>
/// Turns a recorded request into a flow that answers it. A flow lasts longer than history and gets exported and
/// committed, so secrets are left behind. Every value in a flow is a template and a recorded request can come from
/// anyone, so whatever is copied is escaped: braces in it never run.
/// </summary>
public static class HistoryFlowBuilder
{
    private const string StarterBody = "{\n  \"message\": \"OK\"\n}";

    /// <summary>Headers whose values say how to read or answer the request. Any other header keeps its name only.</summary>
    private static readonly HashSet<string> SafeHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "accept-language", "api-version", "content-language", "content-type", "prefer", "soapaction",
        "x-api-version", "x-ms-version", "x-requested-with",
    };

    /// <summary>Headers about the connection, the client or the proxies on the way: a new request gets its own.</summary>
    private static readonly HashSet<string> ConnectionHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept-encoding", "baggage", "cache-control", "connection", "content-length", "correlation-context", "date", "dnt", "expect",
        "forwarded", "host", "keep-alive", "origin", "pragma", "priority", "referer", "request-id", "te", "traceparent", "tracestate",
        "trailer", "transfer-encoding", "upgrade", "upgrade-insecure-requests", "user-agent", "via", "x-real-ip", "x-request-id", "x-correlation-id",
    };

    /// <summary>Why a request can't become a flow, or null when it can.</summary>
    public static string? Problem(HistoryEntry entry)
    {
        if (entry.Kind == HistoryKinds.Callback)
        {
            return "We made this call ourselves, so there is no incoming request to answer.";
        }

        return entry.Method.Length is 0 or > 16 || !entry.Method.All(char.IsAsciiLetter)
            ? $"Flows can't match {entry.Method} requests."
            : null;
    }

    public static HistoryFlowDraft Build(HistoryEntry entry, HistoryFlowChoices choices)
    {
        var scrubber = new SecretScrubber();
        var method = entry.Method.ToUpperInvariant();
        var path = ReadPath(entry.Path, choices.AnyId, scrubber);
        var (example, note) = Example(entry, method, path.Example, scrubber);

        var canCopy = CanCopyAnswer(entry, out var answer);
        var copy = canCopy && choices.CopyAnswer;
        var name = $"{method} {path.Template}";
        var flow = new FlowInput(
            name.Length > 120 ? name[..119] + "…" : name,
            $"Made from a request recorded on {entry.Timestamp:yyyy-MM-dd HH:mm} UTC.",
            method,
            path.Template,
            0,
            true,
            [new BranchDto(FlowBranch.CatchAllName, true, true, [], copy ? CopiedAnswer(entry, answer) : Starter(method))],
            example);

        return new HistoryFlowDraft(flow, path.HasIds, canCopy, scrubber.Hidden, copy ? SecretsIn(entry, answer) : [], note);
    }

    private static List<ProcessorStepDto> Starter(string method)
    {
        List<ProcessorStepDto> steps = [new(ResponseSetupProcessor.TypeName, true, new JsonObject { ["statusCode"] = 200, ["headers"] = new JsonArray() })];
        if (method != "HEAD")
        {
            steps.Add(new ProcessorStepDto("scriban-body", true, new JsonObject { ["template"] = StarterBody, ["contentType"] = "application/json" }));
        }

        return steps;
    }

    /// <summary>
    /// Only an answer a flow gave: our own 404 for an unmatched request repeats the request, sign-in headers included.
    /// A failed run's answer is about the failure, so that isn't offered either.
    /// </summary>
    private static bool CanCopyAnswer(HistoryEntry entry, out string body)
    {
        body = string.Empty;
        return entry is { FlowId: not null, Error: null, ResponseBodyTruncated: false, StatusCode: >= 200 and <= 599 }
            && TryDecode(entry.ResponseBodyData, out body)
            && ResponseHeader(entry, "Content-Encoding") is null
            && MediaType(entry.ResponseContentType) != "text/event-stream";
    }

    private static List<ProcessorStepDto> CopiedAnswer(HistoryEntry entry, string body)
    {
        var headers = new JsonArray();
        if (!string.IsNullOrWhiteSpace(entry.ResponseContentType) && ValueChecks.MediaType(entry.ResponseContentType) is null)
        {
            headers.Add(new JsonObject { ["name"] = "Content-Type", ["value"] = FakeValues.EscapeTemplate(entry.ResponseContentType) });
        }

        List<ProcessorStepDto> steps =
        [
            new(ResponseSetupProcessor.TypeName, true, new JsonObject { ["statusCode"] = entry.StatusCode, ["headers"] = headers }),
        ];
        if (body.Length > 0)
        {
            steps.Add(new ProcessorStepDto("scriban-body", true, new JsonObject { ["template"] = FakeValues.EscapeTemplate(body), ["contentType"] = "" }));
        }

        return steps;
    }

    private static IReadOnlyList<string> SecretsIn(HistoryEntry entry, string body)
    {
        var scrubber = new SecretScrubber();
        if (body.Length > 0 && scrubber.Json(body) is null && (XmlTools.IsXmlType(entry.ResponseContentType) ? scrubber.Xml(body) : null) is null)
        {
            scrubber.Value("body", body);
        }

        return scrubber.Hidden;
    }

    private static (string Template, string Example, bool HasIds) ReadPath(string recorded, bool anyId, SecretScrubber scrubber)
    {
        var template = new List<string>();
        var example = new List<string>();
        var hasIds = false;
        int values = 0, ids = 0;
        var previous = string.Empty;
        foreach (var segment in recorded.TrimStart('/').Split('/'))
        {
            SecretScrubber.CleanText(segment, out var secret);
            // /password-reset/9f3c1 or /otp/123456: too short to look random, but we know what it is.
            secret |= segment.Any(char.IsAsciiDigit) && SecretScrubber.IsSecretName(previous);
            if (secret)
            {
                scrubber.Hide("path");
                template.Add(Parameter("value", ++values));
                example.Add("value");
            }
            else if (segment.Contains('?'))
            {
                // A question mark can't be written in a path template.
                template.Add(Parameter("value", ++values));
                example.Add("value");
            }
            else if (IsId(segment))
            {
                hasIds = true;
                template.Add(anyId ? Parameter("id", ++ids) : Literal(segment));
                example.Add(segment);
            }
            else
            {
                template.Add(Literal(segment));
                example.Add(segment);
            }

            previous = segment;
        }

        return ("/" + string.Join('/', template), "/" + string.Join('/', example), hasIds);

        static string Parameter(string name, int number) => number == 1 ? $"{{{name}}}" : $"{{{name}{number}}}";
        static string Literal(string text) => text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
    }

    /// <summary>A number, a GUID or an email address.</summary>
    private static bool IsId(string segment) =>
        (segment.Length > 0 && segment.All(char.IsAsciiDigit)) || Guid.TryParseExact(segment, "D", out _)
        || (segment.IndexOf('@') is > 0 and var at && at < segment.Length - 1);

    private static (TestRequestDto Example, string? Note) Example(HistoryEntry entry, string method, string path, SecretScrubber scrubber)
    {
        string? note = null;
        var query = new List<KeyValueDto>();
        foreach (var (name, values) in QueryHelpers.ParseQuery(entry.QueryString))
        {
            var cleanName = SecretScrubber.CleanText(name, out var odd);
            if (odd)
            {
                scrubber.Hide("query"); // ?<token> with no name.
                continue;
            }

            query.AddRange(values.Select(v => new KeyValueDto(cleanName, FakeValues.EscapeTemplate(scrubber.Value(name, v ?? string.Empty)))));
        }

        var body = Body(entry, scrubber, out var bodyNote);
        var headers = new List<KeyValueDto>();
        foreach (var (name, value) in ReadHeaders(entry.RequestHeaders))
        {
            if (ConnectionHeaders.Contains(name) || FlowPick.IsHeader(name) || name.StartsWith("sec-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("x-forwarded-", StringComparison.OrdinalIgnoreCase)
                || (body is null && name.StartsWith("content-", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string kept;
            if (SafeHeaders.Contains(name))
            {
                // Said to be a form, but it's JSON: the example says so, or its body would be read field by field.
                kept = name.Equals("content-type", StringComparison.OrdinalIgnoreCase) && IsForm(entry) && body?.TrimStart() is ['{' or '[', ..]
                    ? "application/json"
                    : scrubber.Value(name, value);
            }
            else
            {
                scrubber.Hide(name);
                kept = SecretScrubber.Placeholder;
            }

            headers.Add(new KeyValueDto(name, FakeValues.EscapeTemplate(kept)));
        }

        if (query.Count > ExampleRequests.MaxRows || headers.Count > ExampleRequests.MaxRows)
        {
            note = $"We kept the first {ExampleRequests.MaxRows} headers and query values.";
        }

        return (new TestRequestDto(method, FakeValues.EscapeTemplate(path), query.Take(ExampleRequests.MaxRows).ToList(), headers.Take(ExampleRequests.MaxRows).ToList(), body),
            bodyNote ?? note);
    }

    /// <summary>The request body without its secrets. Left out when we can't read it well enough to know where they are.</summary>
    private static string? Body(HistoryEntry entry, SecretScrubber scrubber, out string? note)
    {
        note = null;
        if (entry.RequestBodySize == 0)
        {
            return null;
        }

        if (entry.RequestBodyTruncated || entry.RequestBodySize > ExampleRequests.MaxBodyLength)
        {
            note = "The request body is too big for an example, so we left it out.";
            return null;
        }

        string? clean = null;
        if (TryDecode(entry.RequestBodyData, out var text))
        {
            clean = IsForm(entry) && !IsJsonSentAsForm(entry, text)
                ? Form(text, scrubber)
                : (scrubber.Json(text) ?? scrubber.Xml(text)) is { } structured ? FakeValues.EscapeTemplate(structured) : null;
        }

        if (clean is null)
        {
            note = "The request body isn't JSON, XML or a form, so we can't tell if it holds secrets. We left it out.";
        }
        else if (clean.Length > ExampleRequests.MaxBodyLength)
        {
            clean = null;
            note = "The request body is too big for an example, so we left it out.";
        }

        return clean;
    }

    private static bool IsForm(HistoryEntry entry) => MediaType(entry.RequestContentType) == "application/x-www-form-urlencoded";

    /// <summary>curl -d '{...}' without a Content-Type says it sends a form.</summary>
    private static bool IsJsonSentAsForm(HistoryEntry entry, string text) =>
        IsForm(entry) && text.AsSpan().TrimStart() is ['{' or '[', ..] && new SecretScrubber().Json(text) is not null;

    private static string Form(string text, SecretScrubber scrubber)
    {
        var pairs = new List<string>();
        foreach (var (name, values) in QueryHelpers.ParseQuery(text))
        {
            var cleanName = SecretScrubber.CleanText(name, out var odd);
            if (odd)
            {
                scrubber.Hide("body");
                continue;
            }

            // Escaped before it's encoded: a field is decoded, rendered and encoded again when the example is used.
            pairs.AddRange(values.Select(v =>
                $"{Uri.EscapeDataString(cleanName)}={Uri.EscapeDataString(FakeValues.EscapeTemplate(scrubber.Value(name, v ?? string.Empty)))}"));
        }

        return string.Join('&', pairs);
    }

    private static bool TryDecode(byte[]? data, out string text)
    {
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data ?? []);
            return !text.Contains('\0');
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static string MediaType(string? contentType) => (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();

    private static string? ResponseHeader(HistoryEntry entry, string name) =>
        ReadHeaders(entry.ResponseHeaders).Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

    internal static Dictionary<string, string> ReadHeaders(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
