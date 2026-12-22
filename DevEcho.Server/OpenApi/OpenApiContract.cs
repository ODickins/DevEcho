using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace DevEcho.Server.OpenApi;

/// <summary>An operation in a spec, as found for a request.</summary>
/// <param name="Name">What messages call it, e.g. "GET /pets/{petId}".</param>
internal sealed record ContractOperation(string Name, JsonObject PathItem, JsonObject Operation);

/// <summary>
/// A spec to hold requests and answers against (Validate request, Check response). Where <see cref="OpenApiSpec"/>
/// reads a spec to make flows from it, this keeps it as it was written, so a check sees every keyword.
/// Nothing outside the document is ever read: references to other files or addresses are left alone.
/// </summary>
internal sealed class OpenApiContract
{
    /// <summary>Longest spec a step may hold. Import cuts a spec down to the one operation a flow is about.</summary>
    public const int MaxLength = 5 * 1024 * 1024;

    /// <summary>Some specs lead from anything to everything: any answer of Stripe's comes to a megabyte. Written out with line breaks this is about twice as long.</summary>
    private const int MaxAnswersLength = 48 * 1024;

    /// <summary>A spec and its schemas take tens of times the room of their text, so this is about half a gigabyte at worst.</summary>
    private static readonly RecentCache<OpenApiContract> Recent = new(c => c._size, 16 * 1024 * 1024);

    /// <summary>Compiled schemas kept per spec. Each has everything it refers to in it, so a large spec could otherwise hold itself many times over.</summary>
    private const int MaxSchemas = 50;

    private readonly JsonObject _document;
    private readonly List<Route> _routes = [];
    private readonly ConcurrentDictionary<(JsonNode Schema, bool ForResponse), ContractSchema> _schemas = new(SchemaComparer.Instance);

    private sealed record Route(string RawPath, TemplateMatcher Matcher, IReadOnlyList<bool> Fixed, JsonObject Item);

    private readonly long _size;

    private OpenApiContract(JsonObject document, string version, long size)
    {
        ReadThrough(document);
        _document = document;
        _size = size;
        Version = version;
        BasePaths = (document["servers"] as JsonArray ?? []).OfType<JsonObject>().Select(ServerPath).Where(p => p.Length > 0).Distinct().ToList();
        foreach (var (rawPath, node) in (JsonObject)document["paths"]!)
        {
            if (Resolve(node) is not JsonObject item || rawPath.StartsWith("x-", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var template = FlowCache.ParseTemplate(OpenApiSpec.ToFlowPath(rawPath));
                _routes.Add(new Route(rawPath, new TemplateMatcher(template, new RouteValueDictionary()),
                    template.Segments.Select(s => s.IsSimple && s.Parts[0].IsLiteral).ToList(), item));
            }
            catch (ArgumentException)
            {
                // Not a path a request can have.
            }
        }
    }

    public string Version { get; }

    /// <summary>The paths of the spec's servers, such as "/api/v3". A request may or may not have one in front.</summary>
    public IReadOnlyList<string> BasePaths { get; }

    /// <summary>Until 3.1, whatever stands beside a $ref doesn't count.</summary>
    public bool IgnoresBesideRef => Version.StartsWith("3.0", StringComparison.Ordinal);

    /// <summary>Reads a spec: OpenAPI 3.x as it is, Swagger 2.0 by turning it into 3.0 first.</summary>
    /// <exception cref="OpenApiSpecException">It can't be read; the message says why.</exception>
    public static OpenApiContract Parse(string text) => text.Length <= MaxLength
        ? Recent.GetOrAdd(text, Read)
        : throw new OpenApiSpecException($"The OpenAPI description is over {MaxLength / 1024 / 1024} MB. Keep only the paths this flow is about, or import the spec, which does that for you.");

    /// <summary>Reads a spec being imported, which may be larger and isn't needed again.</summary>
    public static OpenApiContract ParseLarge(string text) => Read(text);

    private static OpenApiContract Read(string t)
    {
        try
        {
            var node = SpecText.Read(t, out var size);
            if ((node as JsonObject)?["swagger"] is not null)
            {
                node = FromSwagger(node);
            }

            if (node is not JsonObject document || document["paths"] is not JsonObject)
            {
                throw new OpenApiSpecException("The OpenAPI description has no paths.");
            }

            return new OpenApiContract(document, Text(document["openapi"]) ?? "3.0", size);
        }
        catch (Exception ex) when (ex is not OpenApiSpecException and not OutOfMemoryException)
        {
            throw new OpenApiSpecException($"The OpenAPI description could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// JsonNode reads its parts when they're first asked for. Doing that now means requests that share the spec only
    /// ever read it, and a property that is there twice is found here.
    /// </summary>
    private static void ReadThrough(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, value) in obj)
                {
                    ReadThrough(value);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    ReadThrough(item);
                }

                break;
        }
    }

    private static JsonNode? FromSwagger(JsonNode swagger)
    {
        var result = OpenApiDocument.Parse(swagger.ToJsonString(), OpenApiConstants.Json, new OpenApiReaderSettings());
        return result.Document is null ? null : JsonNode.Parse(result.Document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0).GetAwaiter().GetResult());
    }

    /// <summary>
    /// The operation for a request. <paramref name="prefix"/> is the part of the path the spec doesn't have; without
    /// one, the path is tried as it is and then without the path of each of the spec's servers.
    /// </summary>
    public ContractOperation? Find(string method, string path, string? prefix, out string problem)
    {
        prefix = OpenApiSpec.NormalizePrefix(prefix);
        string? pathOnly = null;
        foreach (var start in prefix.Length > 0 ? [prefix] : (IEnumerable<string>)["", .. BasePaths])
        {
            if (!new PathString(path).StartsWithSegments(start, StringComparison.OrdinalIgnoreCase, out var rest))
            {
                continue;
            }

            // "/pets/mine" goes before "/pets/{petId}": the first fixed segment decides.
            var matches = _routes.Where(r => r.Matcher.TryMatch(rest.HasValue ? rest : "/", new RouteValueDictionary()))
                .OrderByDescending(r => string.Concat(r.Fixed.Select(f => f ? '1' : '0')), StringComparer.Ordinal);
            foreach (var route in matches)
            {
                pathOnly ??= route.RawPath;
                if (Operation(route.Item, method) is { } operation)
                {
                    problem = string.Empty;
                    return new ContractOperation($"{method} {route.RawPath}", route.Item, operation);
                }
            }
        }

        problem = pathOnly is not null ? $"The spec has {pathOnly}, but no {method} for it."
            : prefix.Length > 0 ? $"The spec has no path for {path} without {prefix} in front."
            : $"The spec has no path for {path}.";
        return null;
    }

    /// <summary>HEAD answers like GET without the body, so a spec rarely lists it.</summary>
    private JsonObject? Operation(JsonObject item, string method) =>
        item[method.ToLowerInvariant()] as JsonObject
        ?? (item["additionalOperations"] as JsonObject)?[method] as JsonObject
        ?? (HttpMethods.IsHead(method) ? item["get"] as JsonObject : null);

    /// <summary>What the spec says about a status code: the code itself, its range ("4XX"), or "default".</summary>
    public JsonObject? Response(ContractOperation operation, int status)
    {
        if (Resolve(operation.Operation["responses"]) is not JsonObject responses)
        {
            return null;
        }

        var code = status.ToString(CultureInfo.InvariantCulture);
        var node = responses[code] ?? responses[$"{code[0]}XX"] ?? responses[$"{code[0]}xx"] ?? responses["default"];
        return Resolve(node) as JsonObject;
    }

    /// <summary>Accepts any value: for a body the spec gives no schema for.</summary>
    public static JsonNode Anything { get; } = new JsonObject();

    /// <summary>A schema in this spec, ready to check with. Made on first use, then kept with the spec.</summary>
    public ContractSchema Schema(JsonNode schema, bool forResponse)
    {
        if (_schemas.Count >= MaxSchemas && !_schemas.ContainsKey((schema, forResponse)))
        {
            _schemas.Clear();
        }

        return _schemas.GetOrAdd((schema, forResponse), static (key, contract) => ContractSchema.Compile(contract, key.Schema, key.ForResponse), this);
    }

    /// <summary>Follows a $ref, and the $ref that leads to. Null when it goes nowhere.</summary>
    public JsonNode? Resolve(JsonNode? node)
    {
        for (var i = 0; i < 32; i++)
        {
            if (node is not JsonObject obj || Text(obj["$ref"]) is not { } reference)
            {
                return node;
            }

            node = Pointer(reference);
        }

        return null;
    }

    /// <summary>What a reference inside the document ("#/components/schemas/Pet") points to; null for anything else.</summary>
    public JsonNode? Pointer(string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        JsonNode? current = _document;
        foreach (var part in reference[2..].Split('/'))
        {
            var key = Uri.UnescapeDataString(part).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            current = current switch
            {
                JsonObject obj => obj[key],
                JsonArray array when int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count => array[index],
                _ => null,
            };
        }

        return current;
    }

    /// <summary>
    /// A small spec with only what an endpoint's answers need, so each imported flow can carry its own. It says
    /// OpenAPI 3.1 whatever the original was, because the schemas in it have been rewritten.
    /// </summary>
    public string? AnswersOf(string rawPath, string method, string title, string pathPrefix)
    {
        if (Resolve(((JsonObject)_document["paths"]!)[rawPath]) is not JsonObject item || Operation(item, method) is not { } operation
            || Resolve(operation["responses"]) is not JsonObject responses)
        {
            return null;
        }

        // A prefix can have parameters ("/{tenant}/api"), which a server address can't.
        var inPath = pathPrefix.Contains('{');
        var schemas = new SchemaWriter(this, "#/components/schemas/", forResponse: true, MaxAnswersLength);
        var answers = new JsonObject();
        foreach (var (code, node) in responses)
        {
            if (Resolve(node) is not JsonObject response || code.StartsWith("x-", StringComparison.Ordinal))
            {
                continue;
            }

            var answer = new JsonObject { ["description"] = Text(response["description"]) ?? string.Empty };
            if (response["headers"] is JsonObject headers)
            {
                var copy = new JsonObject();
                foreach (var (name, header) in headers.Select(h => (h.Key, Resolve(h.Value) as JsonObject)))
                {
                    copy[name] = new JsonObject { ["required"] = IsTrue(header?["required"]), ["schema"] = schemas.Add(header?["schema"]) };
                }

                answer["headers"] = copy;
            }

            if (response["content"] is JsonObject content)
            {
                var copy = new JsonObject();
                foreach (var (type, media) in content.Select(c => (c.Key, Resolve(c.Value) as JsonObject)))
                {
                    copy[type] = media?["schema"] is { } schema ? new JsonObject { ["schema"] = schemas.Add(schema) } : new JsonObject();
                }

                answer["content"] = copy;
            }

            answers[code] = answer;
        }

        var spec = new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject { ["title"] = title, ["version"] = Text(_document["info"]?["version"]) ?? string.Empty },
            ["servers"] = new JsonArray(new JsonObject { ["url"] = pathPrefix.Length == 0 || inPath ? "/" : pathPrefix }),
            ["paths"] = new JsonObject { [inPath ? pathPrefix + "/" + rawPath.TrimStart('/') : rawPath] = new JsonObject { [method.ToLowerInvariant()] = new JsonObject { ["responses"] = answers } } },
        };
        if (schemas.Definitions.Count > 0)
        {
            spec["components"] = new JsonObject { ["schemas"] = schemas.Definitions };
        }

        return spec.ToJsonString(Readable);
    }

    private static readonly JsonSerializerOptions Readable = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A text value, or null for anything else. Specs are written by hand, so any value can be of the wrong kind.</summary>
    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static bool IsTrue(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    private static string ServerPath(JsonObject server)
    {
        var url = Text(server["url"]) ?? string.Empty;
        foreach (var (name, variable) in server["variables"] as JsonObject ?? [])
        {
            url = url.Replace($"{{{name}}}", Text((variable as JsonObject)?["default"]) ?? string.Empty, StringComparison.Ordinal);
        }

        return OpenApiSpec.PathOfUrl(url);
    }

    private sealed class SchemaComparer : IEqualityComparer<(JsonNode Schema, bool ForResponse)>
    {
        public static readonly SchemaComparer Instance = new();

        public bool Equals((JsonNode Schema, bool ForResponse) x, (JsonNode Schema, bool ForResponse) y) =>
            ReferenceEquals(x.Schema, y.Schema) && x.ForResponse == y.ForResponse;

        public int GetHashCode((JsonNode Schema, bool ForResponse) key) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Schema), key.ForResponse);
    }
}
