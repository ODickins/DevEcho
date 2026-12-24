using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing.Processors;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;

namespace DevEcho.Server.OpenApi;

/// <summary>
/// Makes a flow from an endpoint in a spec: it takes whatever comes in and answers with fake data in the shape the
/// spec promises, after a short delay so it feels like a real service.
/// The success answer is the first branch. The spec's other answers follow, each asked for with a
/// "Prefer: code=404" header (the convention Prism uses).
/// </summary>
/// <param name="spec">The spec the endpoints come from.</param>
/// <param name="pathPrefix">Goes in front of every path, e.g. "/api/v3".</param>
/// <param name="preferExamples">Answer with the spec's own examples where it has them, instead of new fake data each time.</param>
/// <param name="contract">The same spec, to give every flow a Check response step with its own part of it; null for no such step.</param>
internal sealed class OpenApiFlowBuilder(OpenApiSpec spec, string pathPrefix, bool preferExamples, OpenApiContract? contract = null)
{
    /// <summary>The delay every imported answer gets: 80 ms, give or take 25%.</summary>
    public const int DelayMilliseconds = 80;
    public const int DelayMarginPercent = 25;

    private const int MaxNameLength = 200;
    private const int MaxDescriptionLength = 2000;

    private readonly string _prefix = OpenApiSpec.NormalizePrefix(pathPrefix);

    public string PathOf(OpenApiEndpoint endpoint) => _prefix + endpoint.Path;

    /// <summary>What the flow is called: the operation's summary, else its id, else the method and path.</summary>
    public static string NameOf(OpenApiEndpoint endpoint)
    {
        var name = new[] { endpoint.Operation.Summary, endpoint.Operation.OperationId }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
            ?? $"{endpoint.Method} {endpoint.RawPath}";
        return Shorten(string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.'), MaxNameLength);
    }

    public FlowInput Build(OpenApiEndpoint endpoint)
    {
        var check = contract?.AnswersOf(endpoint.RawPath, endpoint.Method, spec.Title, _prefix);
        var answers = Answers(endpoint.Operation);
        var success = answers.FirstOrDefault(a => a.Status is >= 200 and < 300 && !a.IsDefault)
            ?? answers.FirstOrDefault(a => a.Status is < 400 && !a.IsDefault);
        var standard = answers.FirstOrDefault(a => a.IsDefault);
        if (success is null)
        {
            // Only "default", or only errors: "default" is then what a good call gets.
            success = standard is null ? new Answer(200, null, false) : standard with { Status = 200 };
            standard = null;
        }

        var others = answers.Where(a => a.Status != success.Status && !a.IsDefault).ToList();
        var branches = new List<BranchDto>();
        if (others.Count == 0 && standard is null)
        {
            branches.Add(new BranchDto(FlowBranch.CatchAllName, true, true, [], Checked(Steps(endpoint, success, echo: true), check)));
        }
        else
        {
            branches.Add(new BranchDto(Label(success.Status), true, false,
                [new BranchCondition { Source = ConditionSources.Template, Operator = ConditionOperators.Equals, Value = "{{ !((request.headers.prefer ?? '') | string.contains 'code=') }}" }],
                Checked(Steps(endpoint, success, echo: true), check)));
            branches.AddRange(others.Select(answer => new BranchDto(Label(answer.Status), true, false,
                [new BranchCondition { Source = ConditionSources.Header, Key = "Prefer", Operator = ConditionOperators.Regex, Value = $"code=\"?{answer.Status}\\b", IgnoreCase = true }],
                Checked(Steps(endpoint, answer, echo: false), check))));
            branches.Add(new BranchDto(FlowBranch.CatchAllName, true, true, [], standard is not null
                ? Checked(Steps(endpoint, standard with { Status = 500 }, echo: false), check)
                : [
                    Setup(404, []),
                    Delay(),
                    Body("{\n  \"errorMessage\": \"The spec has no answer with the code asked for in the Prefer header.\"\n}", "application/json"),
                ]));
        }

        return new FlowInput(NameOf(endpoint), Describe(endpoint, branches.Count > 1), endpoint.Method, PathOf(endpoint), 0, true, branches, ExampleRequest(endpoint));
    }

    private sealed record Answer(int Status, IOpenApiResponse? Response, bool IsDefault);

    /// <summary>The responses as status codes. "4XX" counts as 400, and 1xx codes can't end a request.</summary>
    private static List<Answer> Answers(OpenApiOperation operation)
    {
        var answers = new List<Answer>();
        foreach (var (key, response) in operation.Responses ?? [])
        {
            var code = key.Trim().ToUpperInvariant().Replace("X", "0", StringComparison.Ordinal);
            if (code == "DEFAULT")
            {
                answers.Add(new Answer(0, response, true));
            }
            else if (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var status) && status is >= 200 and <= 599
                     && answers.All(a => a.Status != status))
            {
                answers.Add(new Answer(status, response, false));
            }
        }

        return [.. answers.OrderBy(a => a.Status)];
    }

    private static string Label(int status) => $"{status} {ReasonPhrases.GetReasonPhrase(status)}".TrimEnd();

    private string Describe(OpenApiEndpoint endpoint, bool hasOtherAnswers)
    {
        var from = $"Imported from {spec.Title} {spec.Version}".TrimEnd() + $" ({endpoint.Id}).";
        if (hasOtherAnswers)
        {
            from += " Send the header \"Prefer: code=404\" (or another code from the spec) to get that answer instead.";
        }

        from = Shorten(from, MaxDescriptionLength);
        var text = endpoint.Operation.Description?.Trim() ?? string.Empty;
        var room = MaxDescriptionLength - from.Length - 2;
        return text.Length == 0 || room < 50 ? from : $"{Shorten(text, room)}\n\n{from}";
    }

    private List<ProcessorStepDto> Steps(OpenApiEndpoint endpoint, Answer answer, bool echo)
    {
        var headers = new List<(string Name, string Value)>();
        foreach (var (name, header) in answer.Response?.Headers ?? new Dictionary<string, IOpenApiHeader>())
        {
            // The body decides these.
            if (!string.IsNullOrWhiteSpace(name) && FakeValues.NormalizeName(name) is not ("contenttype" or "contentlength" or "contentencoding" or "transferencoding"))
            {
                headers.Add((name, header.Example is JsonValue example ? FakeValue.Fixed(example).ToText()
                    : FakeValues.NormalizeName(name) == "location" ? "/{{ guid }}"
                    : Writer(false).Text(header.Schema, name)));
            }
        }

        var steps = new List<ProcessorStepDto> { Setup(answer.Status, headers), Delay() };
        if (answer.Status is not (204 or 205 or 304) && endpoint.Method != "HEAD" && PickContent(answer.Response?.Content) is var (contentType, media))
        {
            steps.Add(Body(ResponseBody(endpoint, contentType, media, echo), contentType));
        }

        return steps;
    }

    /// <summary>The steps, with the answer held against the spec at the end.</summary>
    private static List<ProcessorStepDto> Checked(List<ProcessorStepDto> steps, string? spec)
    {
        if (spec is { Length: <= OpenApiContract.MaxLength })
        {
            steps.Add(new ProcessorStepDto(CheckResponseProcessor.TypeName, true, new JsonObject { ["openApi"] = spec }));
        }

        return steps;
    }

    private static ProcessorStepDto Setup(int status, IEnumerable<(string Name, string Value)> headers) =>
        new(ResponseSetupProcessor.TypeName, true, new JsonObject
        {
            ["statusCode"] = status,
            ["headers"] = new JsonArray([.. headers.Select(h => (JsonNode)new JsonObject { ["name"] = h.Name, ["value"] = h.Value })]),
        });

    private static ProcessorStepDto Delay() => new(DelayProcessor.TypeName, true, new JsonObject
    {
        ["milliseconds"] = DelayMilliseconds,
        ["randomMarginPercent"] = DelayMarginPercent,
    });

    private static ProcessorStepDto Body(string template, string contentType) => new(ScribanBodyProcessor.TypeName, true, new JsonObject
    {
        ["template"] = template,
        ["contentType"] = contentType,
    });

    private FakeBodyWriter Writer(bool forRequest, Func<string, SchemaShape, string?>? echo = null) => new(forRequest, preferExamples, echo);

    /// <summary>JSON when the endpoint speaks it, then XML, then whatever it has.</summary>
    private static (string ContentType, IOpenApiMediaType? Media)? PickContent(IDictionary<string, IOpenApiMediaType>? content)
    {
        if (content is not { Count: > 0 })
        {
            return null;
        }

        var (key, media) = content.OrderBy(c => Rank(c.Key)).First();
        var type = key.Trim();
        return (type.Contains('*') || type.Length == 0 ? "application/json" : type, media);
    }

    private static int Rank(string contentType) =>
        contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ? 0
        : IsJson(contentType) ? 1
        : contentType.Contains('*') ? 2
        : IsXml(contentType) ? 3
        : contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? 4
        : 5;

    private static bool IsJson(string contentType) => MediaType(contentType) is var type && (type.EndsWith("/json", StringComparison.Ordinal) || type.EndsWith("+json", StringComparison.Ordinal));

    private static bool IsXml(string contentType) => MediaType(contentType) is var type && (type.EndsWith("/xml", StringComparison.Ordinal) || type.EndsWith("+xml", StringComparison.Ordinal));

    private static string MediaType(string contentType) => contentType.Split(';')[0].Trim().ToLowerInvariant();

    private string ResponseBody(OpenApiEndpoint endpoint, string contentType, IOpenApiMediaType? media, bool echo)
    {
        var example = ExampleOf(media);
        // Without a schema the example is all we know.
        if (example is not null && (preferExamples || (media?.Schema ?? media?.ItemSchema) is null || !(IsJson(contentType) || IsXml(contentType))))
        {
            return example is JsonValue value && value.TryGetValue<string>(out var text)
                ? FakeValues.EscapeTemplate(IsJson(contentType) && !IsJsonText(text) ? FakeValues.ToJson(value) : text)
                : FakeBodyWriter.Literal(example);
        }

        if (IsJson(contentType))
        {
            return Writer(false, echo ? Echo(endpoint) : null).Json(media?.Schema);
        }

        if (IsXml(contentType))
        {
            return Writer(false).Xml(media?.Schema, null);
        }

        if (MediaType(contentType) == "text/event-stream" && (media?.ItemSchema ?? media?.Schema) is { } events)
        {
            return $"data: {{{{ capture event }}}}{Writer(false).Json(events)}{{{{ end }}}}{{{{ event | string.replace \"\\n\" \"\" }}}}\n\n";
        }

        return SchemaShape.From(media?.Schema) is { IsScalar: true } shape && shape.Format != "binary"
            ? Writer(false).Text(media!.Schema, null)
            : "Fake file content";
    }

    private static bool IsJsonText(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonNode? ExampleOf(IOpenApiMediaType? media) =>
        media?.Example ?? media?.Examples?.Values.Select(e => e.Value ?? e.DataValue).FirstOrDefault(v => v is not null);

    /// <summary>
    /// Makes the answer fit the call: GET /pets/7 gives pet 7, creating "Rex" gives back "Rex", and page=2 says page 2.
    /// </summary>
    private static Func<string, SchemaShape, string?> Echo(OpenApiEndpoint endpoint)
    {
        var route = endpoint.Parameters.Where(p => p.In == ParameterLocation.Path).ToList();
        var last = route.FirstOrDefault(p => endpoint.RawPath.TrimEnd('/').EndsWith($"{{{p.Name}}}", StringComparison.Ordinal));
        var query = endpoint.Parameters.Where(p => p.In == ParameterLocation.Query).ToList();
        var sent = PickContent(endpoint.Operation.RequestBody?.Content) is var (contentType, media) && IsJson(contentType)
            ? SchemaShape.From(media?.Schema)
            : null;

        return (name, shape) =>
        {
            var normalized = FakeValues.NormalizeName(name);
            if (route.FirstOrDefault(p => FakeValues.NormalizeName(p.Name) == normalized) is { } own)
            {
                return FromText("request.route", OpenApiSpec.RouteName(own.Name!), shape);
            }

            if (normalized == "id" && last is not null)
            {
                return FromText("request.route", OpenApiSpec.RouteName(last.Name!), shape);
            }

            if (sent?.Properties.FirstOrDefault(p => p.Key == name) is { Value: { ReadOnly: false } property } && SchemaShape.From(property)?.Type == shape.Type)
            {
                return FakeValues.Member("request.json", name);
            }

            return query.FirstOrDefault(p => p.Name == name && SchemaShape.From(p.Schema)?.Type == shape.Type) is { } parameter
                ? FromText("request.query", parameter.Name!, shape)
                : null;
        };
    }

    /// <summary>Paths and queries are text, so a number is read out of it; anything else falls back to fake data.</summary>
    private static string? FromText(string source, string name, SchemaShape shape)
    {
        var member = FakeValues.Member(source, name);
        return shape.Type switch
        {
            JsonSchemaType.String => member,
            JsonSchemaType.Integer => $"({member} | string.to_long)",
            JsonSchemaType.Number => $"({member} | string.to_double)",
            _ => null,
        };
    }

    /// <summary>A request that fits the spec, for the Test dialog and Copy as cURL.</summary>
    private TestRequestDto ExampleRequest(OpenApiEndpoint endpoint)
    {
        var path = PathOf(endpoint);
        foreach (var parameter in endpoint.Parameters.Where(p => p.In == ParameterLocation.Path))
        {
            path = path.Replace($"{{{OpenApiSpec.RouteName(parameter.Name!)}}}", ParameterValue(parameter, inPath: true), StringComparison.Ordinal);
        }

        var query = endpoint.Parameters.Where(p => p is { In: ParameterLocation.Query, Required: true })
            .Take(ExampleRequests.MaxRows)
            .Select(p => new KeyValueDto(p.Name, ParameterValue(p)))
            .ToList();
        var headers = endpoint.Parameters.Where(p => p is { In: ParameterLocation.Header, Required: true })
            .Take(ExampleRequests.MaxRows - 1)
            .Select(p => new KeyValueDto(p.Name, ParameterValue(p)))
            .ToList();

        string? body = null;
        if (PickContent(endpoint.Operation.RequestBody?.Content) is var (contentType, media))
        {
            var example = ExampleOf(media);
            body = example is not null && (preferExamples || media?.Schema is null)
                ? example is JsonValue value && value.TryGetValue<string>(out var text) ? FakeValues.EscapeTemplate(text) : FakeBodyWriter.Literal(example)
                : IsJson(contentType) ? Writer(true).Json(media?.Schema)
                : IsXml(contentType) ? Writer(true).Xml(media?.Schema, null)
                : MediaType(contentType) == "application/x-www-form-urlencoded" ? Form(media?.Schema)
                : null;
            if (body?.Length > ExampleRequests.MaxBodyLength)
            {
                body = null;
            }

            if (body is not null)
            {
                headers.Add(new KeyValueDto("Content-Type", contentType));
            }
        }

        return new TestRequestDto(endpoint.Method, path, query, headers, body);
    }

    private string ParameterValue(IOpenApiParameter parameter, bool inPath = false)
    {
        var example = parameter.Example ?? parameter.Examples?.Values.Select(e => e.Value ?? e.DataValue).FirstOrDefault(v => v is not null);
        var text = example is JsonValue value
            ? FakeValue.Fixed(value).ToText()
            : Writer(true).Text(parameter.Schema ?? parameter.Content?.Values.FirstOrDefault()?.Schema, parameter.Name);
        // A name or sentence could bring spaces or slashes into the path; one word never does.
        return !inPath || text.Length > 0 && !text.AsSpan().ContainsAny("/?# ") ? text
            : text is "{{ guid }}" || text.StartsWith("{{ fake.between", StringComparison.Ordinal) || text.StartsWith("{{ fake.pick", StringComparison.Ordinal) ? text
            : "{{ fake.word }}";
    }

    /// <summary>Form fields, URL encoded with their templates, the way the example request editor stores them.</summary>
    private string? Form(IOpenApiSchema? schema)
    {
        if (SchemaShape.From(schema) is not { } shape)
        {
            return null;
        }

        var required = shape.Properties.Where(p => shape.Required.Contains(p.Key) && !p.Value.ReadOnly).ToList();
        // With nothing required, a few fields still show what it takes.
        var fields = required.Count > 0 ? required : shape.Properties.Where(p => !p.Value.ReadOnly && SchemaShape.From(p.Value)?.IsScalar == true).Take(5).ToList();
        return fields.Count == 0 ? null
            : string.Join('&', fields.Select(p => $"{WebUtility.UrlEncode(p.Key)}={WebUtility.UrlEncode(Writer(true).Text(p.Value, p.Key))}"));
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
}
