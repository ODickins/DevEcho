using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevEcho.Server.OpenApi;

/// <summary>
/// Rewrites a spec's schemas as plain JSON Schema (2020-12), which is also what OpenAPI 3.1 uses. Only the keywords
/// that decide whether a value fits are kept: no ids, no references outside the spec, nothing that has to be fetched.
/// Each schema that is referred to is written once, under <see cref="Definitions"/>, however often it is used.
/// </summary>
/// <param name="definitionsAt">Where the definitions will be, e.g. "#/$defs/".</param>
/// <param name="forResponse">Properties a response may not have (writeOnly) aren't required in one; the same goes for readOnly in a request.</param>
/// <param name="maxLength">
/// About how long the definitions may get together. Past that the rest is marked as left out, and accepts anything.
/// The ones nearest to the answer are written first, so what's lost is deep inside.
/// </param>
internal sealed class SchemaWriter(OpenApiContract contract, string definitionsAt, bool forResponse, int maxLength = int.MaxValue)
{
    /// <summary>More than any real operation uses; GitHub's largest needs a few hundred.</summary>
    private const int MaxDefinitions = 5000;

    /// <summary>How many schemas may lead to each other for one and the same value.</summary>
    private const int MaxChain = 100;

    /// <summary>Marks a schema that import left out to keep the spec small.</summary>
    private const string LeftOut = "x-left-out";

    private static readonly HashSet<string> Plain =
    [
        "enum", "const", "multipleOf", "minLength", "maxLength", "format", "minItems", "maxItems", "uniqueItems",
        "minContains", "maxContains", "minProperties", "maxProperties", "dependentRequired",
    ];

    /// <summary>Keywords holding one schema. True: it is about the same value; false: about something inside it.</summary>
    private static readonly Dictionary<string, bool> Single = new()
    {
        ["not"] = true, ["if"] = true, ["then"] = true, ["else"] = true,
        ["items"] = false, ["additionalProperties"] = false, ["contains"] = false, ["propertyNames"] = false,
        ["unevaluatedProperties"] = false, ["unevaluatedItems"] = false,
    };

    private static readonly Dictionary<string, bool> Lists = new() { ["allOf"] = true, ["anyOf"] = true, ["oneOf"] = true, ["prefixItems"] = false };
    private static readonly Dictionary<string, bool> Maps = new() { ["properties"] = false, ["patternProperties"] = false, ["dependentSchemas"] = true };
    private static readonly HashSet<string> Types = ["object", "array", "string", "number", "integer", "boolean", "null"];

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Queue<(string Name, JsonNode Schema)> _waiting = new();
    private bool _cut;

    /// <summary>Writing a smaller spec, to be read again later, rather than a schema to check with.</summary>
    private readonly bool _forSpec = maxLength < int.MaxValue;
    private long _length;

    public JsonObject Definitions { get; } = [];

    /// <summary>References we couldn't follow. What they stand for is accepted as it is.</summary>
    public SortedSet<string> Unresolved { get; } = new(StringComparer.Ordinal);

    /// <summary>The schema, with everything it refers to added to <see cref="Definitions"/>.</summary>
    public JsonNode Add(JsonNode? schema)
    {
        var written = Write(schema);
        while (_waiting.TryDequeue(out var next))
        {
            if (_length > maxLength)
            {
                Definitions[next.Name] = new JsonObject { [LeftOut] = true };
                continue;
            }

            var definition = Write(next.Schema);
            Definitions[next.Name] = definition;
            if (_forSpec)
            {
                _length += definition.ToJsonString().Length;
            }
        }

        return written;
    }

    /// <summary>One JSON Schema document: the schema with its definitions, and no way to go round in circles.</summary>
    public JsonObject Document(JsonNode? schema)
    {
        var root = Add(schema) as JsonObject ?? [];
        var visited = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var name in Definitions.Select(d => d.Key).ToList())
        {
            CutLoops(name, visited, 0);
        }

        Tidy(root);
        foreach (var definition in Definitions.Select(d => d.Value).OfType<JsonObject>())
        {
            Tidy(definition);
        }

        root["$defs"] = Definitions;
        return root;
    }

    /// <summary>The schemas directly inside a written one, and whether each is about the same value.</summary>
    internal static IEnumerable<(string Keyword, string? Name, JsonObject Schema, bool SameValue)> Children(JsonObject schema)
    {
        foreach (var (keyword, value) in schema)
        {
            if (Single.TryGetValue(keyword, out var same) && value is JsonObject one)
            {
                yield return (keyword, null, one, same);
            }
            else if (Lists.TryGetValue(keyword, out same) && value is JsonArray list)
            {
                foreach (var item in list.OfType<JsonObject>())
                {
                    yield return (keyword, null, item, same);
                }
            }
            else if (Maps.TryGetValue(keyword, out same) && value is JsonObject map)
            {
                foreach (var (name, item) in map)
                {
                    if (item is JsonObject named)
                    {
                        yield return (keyword, name, named, same);
                    }
                }
            }
        }
    }

    private JsonNode Write(JsonNode? node)
    {
        if (node is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            return node!.DeepClone();
        }

        if (node is not JsonObject schema)
        {
            return new JsonObject();
        }

        if (OpenApiContract.IsTrue(schema[LeftOut]))
        {
            Unresolved.Add("parts that import left out");
            return new JsonObject();
        }

        var result = new JsonObject();
        if (OpenApiContract.Text(schema["$ref"]) is { } reference)
        {
            if (contract.Pointer(reference) is { } target)
            {
                result["$ref"] = definitionsAt + NameFor(reference, target);
            }
            else if (_forSpec)
            {
                return new JsonObject { [LeftOut] = true };
            }
            else
            {
                Unresolved.Add(reference);
            }

            if (contract.IgnoresBesideRef)
            {
                return result;
            }
        }

        foreach (var (keyword, value) in schema)
        {
            if (value is null)
            {
                if (keyword == "const")
                {
                    result[keyword] = null;
                }
            }
            else if (keyword == "pattern")
            {
                if (OpenApiContract.Text(value) is { } pattern && IsUsable(pattern))
                {
                    result[keyword] = pattern;
                }
            }
            else if (Plain.Contains(keyword))
            {
                result[keyword] = value.DeepClone();
            }
            else if (Single.ContainsKey(keyword))
            {
                result[keyword] = Write(value);
            }
            else if (Lists.ContainsKey(keyword) && value is JsonArray { Count: > 0 } list)
            {
                // The discriminator says which one applies, so the others matching as well is no problem.
                var name = keyword == "oneOf" && schema["discriminator"] is not null ? "anyOf" : keyword;
                if (!result.ContainsKey(name))
                {
                    result[name] = new JsonArray([.. list.Select(Write)]);
                }
            }
            else if (Maps.ContainsKey(keyword) && value is JsonObject map)
            {
                var copy = new JsonObject();
                foreach (var (name, item) in map)
                {
                    if (keyword != "patternProperties" || IsUsable(name))
                    {
                        copy[name] = Write(item);
                    }
                }

                result[keyword] = copy;
            }
        }

        WriteType(schema, result);
        WriteLimits(schema, result);
        WriteRequired(schema, result);
        return OrNull(schema, result);
    }

    /// <summary>Patterns are written for JavaScript, and .NET doesn't read every one of those.</summary>
    private bool IsUsable(string pattern)
    {
        if (_forSpec)
        {
            return true;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.None, SchemaEffort.PatternTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            Unresolved.Add($"the pattern {(pattern.Length > 60 ? pattern[..60] + "…" : pattern)}");
            return false;
        }
    }

    private static void WriteType(JsonObject schema, JsonObject result)
    {
        var types = (schema["type"] switch { JsonArray several => several.Select(OpenApiContract.Text), var one => [OpenApiContract.Text(one)] })
            .OfType<string>().Where(Types.Contains).Distinct().ToList();
        if (types.Count > 0)
        {
            result["type"] = types.Count == 1 ? types[0] : new JsonArray([.. types.Select(t => (JsonNode)t)]);
        }
    }

    /// <summary>3.0 says "minimum: 0, exclusiveMinimum: true"; JSON Schema now says "exclusiveMinimum: 0".</summary>
    private static void WriteLimits(JsonObject schema, JsonObject result)
    {
        foreach (var (limit, exclusive) in (ReadOnlySpan<(string, string)>)[("minimum", "exclusiveMinimum"), ("maximum", "exclusiveMaximum")])
        {
            var isExclusive = schema[exclusive]?.GetValueKind() == JsonValueKind.True;
            if (schema[limit] is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
            {
                result[isExclusive ? exclusive : limit] = value.DeepClone();
            }

            if (schema[exclusive] is JsonValue own && own.GetValueKind() == JsonValueKind.Number)
            {
                result[exclusive] = own.DeepClone();
            }
        }
    }

    private void WriteRequired(JsonObject schema, JsonObject result)
    {
        if (schema["required"] is not JsonArray required)
        {
            return;
        }

        var properties = schema["properties"] as JsonObject;
        var absent = forResponse ? "writeOnly" : "readOnly";
        var names = required.Select(OpenApiContract.Text).OfType<string>().Distinct()
            .Where(name => (contract.Resolve(properties?[name]) as JsonObject)?[absent]?.GetValueKind() != JsonValueKind.True)
            .ToList();
        if (names.Count > 0)
        {
            result["required"] = new JsonArray([.. names.Select(n => (JsonNode)n)]);
        }
    }

    /// <summary>
    /// 3.0's "nullable". The letter of 3.0 wants null in the enum too, and a type beside it, but generators often leave
    /// those out and mean "or null" all the same.
    /// </summary>
    private static JsonObject OrNull(JsonObject schema, JsonObject result)
    {
        if (schema["nullable"]?.GetValueKind() != JsonValueKind.True)
        {
            return result;
        }

        if (result["type"] is JsonValue type && !result.ContainsKey("enum") && !Lists.Keys.Any(result.ContainsKey) && OpenApiContract.Text(type) is { } name)
        {
            result["type"] = new JsonArray(name, "null");
            return result;
        }

        return new JsonObject { ["anyOf"] = new JsonArray(result, new JsonObject { ["type"] = "null" }) };
    }

    private string NameFor(string reference, JsonNode target)
    {
        if (_names.TryGetValue(reference, out var known))
        {
            return known;
        }

        if (_names.Count >= MaxDefinitions)
        {
            throw new OpenApiSpecException($"One answer in the spec uses more than {MaxDefinitions} schemas, which is more than we check.");
        }

        // Component names are what the spec's author knows them by. Anything else gets a name that is safe in a reference.
        var last = reference[(reference.LastIndexOf('/') + 1)..];
        var name = last.Length is > 0 and <= 100 && last.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? last : "schema";
        var unique = name;
        for (var i = 2; !_taken.Add(unique); i++)
        {
            unique = string.Create(CultureInfo.InvariantCulture, $"{name}-{i}");
        }

        _names[reference] = unique;
        _waiting.Enqueue((unique, target));
        return unique;
    }

    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);

    /// <summary>
    /// A schema that needs itself for the same value never ends: Pet is one of Cat or Dog, and Cat is all of Pet and more.
    /// The reference that closes such a loop is dropped.
    /// </summary>
    /// <param name="visited">False while the definition is being followed, true once it's done.</param>
    private void CutLoops(string name, Dictionary<string, bool> visited, int chain)
    {
        if (!visited.TryAdd(name, false))
        {
            return;
        }

        if (Definitions[name] is JsonObject definition)
        {
            Follow(definition, visited, chain);
        }

        visited[name] = true;
    }

    private void Follow(JsonObject schema, Dictionary<string, bool> visited, int chain)
    {
        if (chain > MaxChain)
        {
            throw new OpenApiSpecException($"The spec has more than {MaxChain} schemas that build on each other, which is more than we check.");
        }

        if (OpenApiContract.Text(schema["$ref"]) is { } reference)
        {
            var name = reference[definitionsAt.Length..];
            if (visited.TryGetValue(name, out var done) && !done)
            {
                schema.Remove("$ref");
                _cut = true;
            }
            else
            {
                CutLoops(name, visited, chain + 1);
            }
        }

        foreach (var child in Children(schema).Where(c => c.SameValue).ToList())
        {
            Follow(child.Schema, visited, chain + 1);
        }
    }

    /// <summary>
    /// Leaving something out makes a schema accept more. That is fine, except where accepting more means failing, such as
    /// "not", and "oneOf", which wants exactly one match. An answer is never called wrong over what we left out.
    /// </summary>
    private void Tidy(JsonObject schema)
    {
        foreach (var child in Children(schema).ToList())
        {
            Tidy(child.Schema);
        }

        if (!_cut && Unresolved.Count == 0)
        {
            return;
        }

        foreach (var keyword in (ReadOnlySpan<string>)["not", "if", "then", "else", "maxContains", "unevaluatedProperties", "unevaluatedItems"])
        {
            schema.Remove(keyword);
        }

        if (schema["oneOf"] is { } choices && !schema.ContainsKey("anyOf"))
        {
            schema.Remove("oneOf");
            schema["anyOf"] = choices;
        }
    }
}
