using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace DevEcho.Server.OpenApi;

/// <summary>A schema from a spec, ready to check values against.</summary>
internal sealed class ContractSchema
{
    /// <summary>Most problems listed for one value; after that it's clear enough that it doesn't fit.</summary>
    public const int MaxProblems = 20;

    private const int MaxProblemLength = 300;
    private const int MaxBodyDepth = 128;
    private static readonly JsonDocumentOptions BodyOptions = new() { MaxDepth = MaxBodyDepth };

    /// <summary>These only say that something inside failed; what failed is listed itself.</summary>
    private static readonly HashSet<string> Containers =
    [
        "$ref", "allOf", "properties", "patternProperties", "additionalProperties", "items", "prefixItems",
        "unevaluatedProperties", "unevaluatedItems", "dependentSchemas", "then", "else",
    ];

    private readonly JsonObject _source;
    private readonly JsonSchema _schema;

    private ContractSchema(JsonObject source, JsonSchema schema, IReadOnlyCollection<string> unresolved)
    {
        _source = source;
        _schema = schema;
        Unresolved = unresolved;
    }

    /// <summary>References in the spec that couldn't be followed, such as other files.</summary>
    public IReadOnlyCollection<string> Unresolved { get; }

    public static ContractSchema Compile(OpenApiContract contract, JsonNode schema, bool forResponse)
    {
        var writer = new SchemaWriter(contract, "#/$defs/", forResponse);
        var source = writer.Document(schema);
        try
        {
            // Its own registry: one spec's schemas never become visible to another's.
            var compiled = JsonSchema.FromText(source.ToJsonString(), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
            return new ContractSchema(source, compiled, writer.Unresolved);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new OpenApiSpecException($"A schema in the spec is not valid: {ex.Message}");
        }
    }

    /// <summary>What's wrong with a JSON text, or nothing. <paramref name="name"/> is what the messages call it, e.g. "body".</summary>
    /// <param name="formats">Also hold texts to their format, such as date-time or email.</param>
    public IReadOnlyList<string> Check(string json, string name, bool formats = true)
    {
        try
        {
            try
            {
                if (!new SchemaEffort(_source).IsReasonable(JsonNode.Parse(json, documentOptions: BodyOptions)))
                {
                    return [$"We couldn't check the {name}: its schema would take too much work."];
                }
            }
            catch (ArgumentException)
            {
                return [$"The {name} is not valid JSON: it has the same property twice."];
            }

            using var document = JsonDocument.Parse(json, BodyOptions);
            var result = _schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical, RequireFormatValidation = formats });
            if (result.IsValid)
            {
                return [];
            }

            var problems = new List<string>();
            Collect(result, name, problems);
            return problems.Count > 0 ? problems : [$"The {name} doesn't fit the schema."];
        }
        catch (JsonException ex)
        {
            return [$"The {name} is not valid JSON: {ex.Message}"];
        }
        catch (RegexMatchTimeoutException)
        {
            return [$"We couldn't check the {name}: a pattern in its schema takes too long."];
        }
    }

    private static void Collect(EvaluationResults result, string name, List<string> problems)
    {
        // What fits is skipped with everything in it: a choice that wasn't taken is no problem if another one was.
        if (result.IsValid || problems.Count >= MaxProblems)
        {
            return;
        }

        var where = name + result.InstanceLocation;
        var chosen = Meant(result);
        foreach (var (keyword, message) in result.Errors ?? [])
        {
            if (!Containers.Contains(keyword) && (chosen is null || keyword is not ("anyOf" or "oneOf")))
            {
                var problem = keyword.Length == 0 ? $"{where}: isn't in the schema" : $"{where}: {message}";
                problem = problem.Length > MaxProblemLength ? problem[..MaxProblemLength] + "…" : problem;
                if (problems.Count < MaxProblems && !problems.Contains(problem))
                {
                    problems.Add(problem);
                }
            }
        }

        foreach (var detail in result.Details ?? [])
        {
            if (chosen is null || detail == chosen || !IsChoice(detail))
            {
                Collect(detail, name, problems);
            }
        }
    }

    /// <summary>
    /// Of several choices, the only one for this kind of value: an owner without an email is a wrong owner, and saying
    /// that it isn't null either doesn't help. Null when there is no such one.
    /// </summary>
    private static EvaluationResults? Meant(EvaluationResults result)
    {
        if (result.Errors?.Keys.Any(k => k is "anyOf" or "oneOf") != true)
        {
            return null;
        }

        var left = (result.Details ?? []).Where(d => IsChoice(d) && !IsWrongKind(d, d.InstanceLocation.ToString())).Take(2).ToList();
        return left is [{ IsValid: false } only] ? only : null;
    }

    private static bool IsChoice(EvaluationResults result)
    {
        var path = result.EvaluationPath.ToString().Split('/');
        return path.Length >= 2 && path[^2] is ("anyOf" or "oneOf");
    }

    /// <summary>It wants another type than the value has, rather than something else about it.</summary>
    private static bool IsWrongKind(EvaluationResults result, string location) =>
        !result.IsValid && result.InstanceLocation.ToString() == location
        && (result.Errors?.ContainsKey("type") == true || (result.Details ?? []).Any(d => IsWrongKind(d, location)));
}

/// <summary>
/// Counts the checks a schema makes on a value before they are made. Schemas that refer to each other more than once
/// double the work at every level, so a small spec and a small body can keep a server busy for years.
/// </summary>
internal sealed class SchemaEffort(JsonObject document)
{
    private const long MaxChecks = 1_000_000;
    private const int MaxDepth = 400;

    /// <summary>How long one pattern may take on one text.</summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Checks as good as a millisecond of matching patterns, so patterns get about a second in all.</summary>
    private const int ChecksPerMillisecond = 1000;

    /// <summary>Small things, like comparing two items, that count as one check.</summary>
    private const int SmallPerCheck = 10;

    private readonly Dictionary<string, Regex> _patterns = new(StringComparer.Ordinal);

    private readonly Dictionary<(JsonObject, JsonNode?), long> _known = new(PairComparer.Instance);
    private readonly JsonObject _definitions = document["$defs"] as JsonObject ?? [];

    public bool IsReasonable(JsonNode? value) => Count(document, value, 0) <= MaxChecks;

    private long Count(JsonObject schema, JsonNode? value, int depth)
    {
        if (_known.TryGetValue((schema, value), out var known))
        {
            return known;
        }

        if (depth > MaxDepth || _known.Count > MaxChecks)
        {
            return MaxChecks + 1;
        }

        long total = 1;
        if (OpenApiContract.Text(schema["$ref"]) is { } reference && _definitions[reference["#/$defs/".Length..]] is JsonObject target)
        {
            total += Count(target, value, depth + 1);
        }

        total += Small(schema, value);
        var absent = 0;
        foreach (var (keyword, name, child, sameValue) in SchemaWriter.Children(schema))
        {
            if (total > MaxChecks)
            {
                break;
            }

            if (sameValue)
            {
                total += Count(child, value, depth + 1);
            }
            else if (keyword == "properties")
            {
                if (value is JsonObject obj && obj.TryGetPropertyValue(name!, out var property))
                {
                    total += Count(child, property, depth + 1);
                }
                else
                {
                    absent++;
                }
            }
            else if (keyword == "propertyNames")
            {
                foreach (var (key, _) in value as JsonObject ?? [])
                {
                    total += Count(child, JsonValue.Create(key), depth + 1);
                    if (total > MaxChecks)
                    {
                        break;
                    }
                }
            }
            else
            {
                // Which items or properties it applies to depends on the keywords beside it; all of them is the most it can be.
                IEnumerable<JsonNode?> parts = value switch { JsonObject o => o.Select(p => p.Value), JsonArray a => a, _ => [] };
                foreach (var part in parts)
                {
                    total += Count(child, part, depth + 1);
                    if (total > MaxChecks)
                    {
                        break;
                    }
                }
            }
        }

        total = Math.Min(total + absent / SmallPerCheck, MaxChecks + 1);
        // A null in JSON is no object to tell apart by, and counting it again costs nothing.
        if (value is not null)
        {
            _known[(schema, value)] = total;
        }

        return total;
    }

    /// <summary>What the keywords of the schema itself cost: patterns, long lists of choices, and comparing every item with every other.</summary>
    private long Small(JsonObject schema, JsonNode? value)
    {
        long total = ((schema["enum"] as JsonArray)?.Count ?? 0) / SmallPerCheck;
        if (value is JsonArray items && OpenApiContract.IsTrue(schema["uniqueItems"]))
        {
            total += (long)items.Count * items.Count / 2 / SmallPerCheck;
        }

        if (OpenApiContract.Text(schema["pattern"]) is { } pattern && OpenApiContract.Text(value) is { } text)
        {
            total += Match(pattern, text);
        }

        if (value is JsonObject obj && schema["patternProperties"] is JsonObject patterns)
        {
            foreach (var (name, _) in patterns)
            {
                foreach (var (key, _) in obj)
                {
                    total += Match(name, key);
                    if (total > MaxChecks)
                    {
                        return total;
                    }
                }
            }
        }

        return total;
    }

    /// <summary>Tries a pattern to see what it costs. One that takes too long throws, here rather than in the check itself.</summary>
    private long Match(string pattern, string text)
    {
        if (!_patterns.TryGetValue(pattern, out var regex))
        {
            _patterns[pattern] = regex = new Regex(pattern, RegexOptions.None, PatternTimeout);
        }

        var started = Stopwatch.GetTimestamp();
        _ = regex.IsMatch(text);
        return (long)(Stopwatch.GetElapsedTime(started).TotalMilliseconds * ChecksPerMillisecond);
    }

    private sealed class PairComparer : IEqualityComparer<(JsonObject, JsonNode?)>
    {
        public static readonly PairComparer Instance = new();

        public bool Equals((JsonObject, JsonNode?) x, (JsonObject, JsonNode?) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);

        public int GetHashCode((JsonObject, JsonNode?) pair) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(pair.Item1), pair.Item2 is null ? 0 : RuntimeHelpers.GetHashCode(pair.Item2));
    }
}
