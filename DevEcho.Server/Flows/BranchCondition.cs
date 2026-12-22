using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Flows;

/// <summary>
/// A test against the request. Sources: header, query, route, form (by key), json (dot path such as
/// "user.phones[0]"), xml (XPath with namespaces ignored, such as "//Body/GetOrder/id"), soapOperation (the first
/// element in a SOAP Body, no key), body (raw text, no key) and template (a Scriban template that must render "true").
/// </summary>
public sealed class BranchCondition
{
    public string Source { get; set; } = ConditionSources.Header;
    public string? Key { get; set; }
    public string Operator { get; set; } = ConditionOperators.Equals;
    public string? Value { get; set; }
    public bool IgnoreCase { get; set; }
}

public static class ConditionSources
{
    public const string Header = "header";
    public const string Query = "query";
    public const string Route = "route";
    public const string Form = "form";
    public const string Json = "json";
    public const string Xml = "xml";
    public const string SoapOperation = "soapOperation";
    public const string Body = "body";
    public const string Template = "template";

    public static readonly string[] All = [Header, Query, Route, Form, Json, Xml, SoapOperation, Body, Template];
    public static bool NeedsKey(string source) => source is Header or Query or Route or Form or Json or Xml;
}

public static class ConditionOperators
{
    public new const string Equals = "equals";
    public const string NotEquals = "notEquals";
    public const string Contains = "contains";
    public const string StartsWith = "startsWith";
    public const string Regex = "regex";
    public const string Exists = "exists";
    public const string NotExists = "notExists";

    public static readonly string[] All = [Equals, NotEquals, Contains, StartsWith, Regex, Exists, NotExists];
}

/// <summary>Evaluates branch conditions for a request.</summary>
public sealed class ConditionEvaluator(ScribanRenderer renderer)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public static IReadOnlyList<BranchCondition> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<BranchCondition>>(json, SerializerOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Parses stored conditions; false when they're unreadable, so the branch can be skipped rather than match everything.</summary>
    public static bool TryParse(string? json, out IReadOnlyList<BranchCondition> conditions)
    {
        conditions = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        try
        {
            conditions = JsonSerializer.Deserialize<List<BranchCondition>>(json, SerializerOptions) ?? [];
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string Serialize(IEnumerable<BranchCondition> conditions) =>
        JsonSerializer.Serialize(conditions, SerializerOptions);

    /// <summary>Returns an error message when the condition is malformed, or null when it is fine.</summary>
    public static string? Validate(BranchCondition condition)
    {
        if (!ConditionSources.All.Contains(condition.Source))
        {
            return $"Unknown source '{condition.Source}'.";
        }

        if (condition.Source == ConditionSources.Template)
        {
            var errors = ScribanRenderer.Validate(condition.Value ?? string.Empty);
            return errors.Count > 0 ? string.Join("; ", errors) : null;
        }

        if (!ConditionOperators.All.Contains(condition.Operator))
        {
            return $"Unknown operator '{condition.Operator}'.";
        }

        if (ConditionSources.NeedsKey(condition.Source) && string.IsNullOrWhiteSpace(condition.Key))
        {
            return $"A {condition.Source} condition needs a key.";
        }

        if (condition.Source == ConditionSources.Xml)
        {
            try
            {
                System.Xml.XPath.XPathExpression.Compile(condition.Key!.Trim());
            }
            catch (System.Xml.XPath.XPathException ex)
            {
                return $"Invalid XPath: {ex.Message}";
            }
        }

        if (condition.Operator == ConditionOperators.Regex)
        {
            try
            {
                _ = new Regex(condition.Value ?? string.Empty, RegexOptions.None, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return $"Invalid regex: {ex.Message}";
            }
        }

        return null;
    }

    public bool Matches(IEnumerable<BranchCondition> conditions, ProcessorContext context) =>
        conditions.All(c => Matches(c, context));

    public bool Matches(BranchCondition condition, ProcessorContext context)
    {
        if (condition.Source == ConditionSources.Template)
        {
            var rendered = renderer.Render(condition.Value ?? string.Empty, context).Trim();
            return rendered.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        var actual = Resolve(condition, context);
        var expected = condition.Value ?? string.Empty;
        var comparison = condition.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return condition.Operator switch
        {
            ConditionOperators.Exists => actual is not null,
            ConditionOperators.NotExists => actual is null,
            ConditionOperators.Equals => actual is not null && string.Equals(actual, expected, comparison),
            ConditionOperators.NotEquals => actual is null || !string.Equals(actual, expected, comparison),
            ConditionOperators.Contains => actual is not null && actual.Contains(expected, comparison),
            ConditionOperators.StartsWith => actual is not null && actual.StartsWith(expected, comparison),
            ConditionOperators.Regex => actual is not null && Regex.IsMatch(
                actual, expected, condition.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None, RegexTimeout),
            _ => false,
        };
    }

    private static string? Resolve(BranchCondition condition, ProcessorContext context)
    {
        var request = context.Request;
        var key = condition.Key?.Trim() ?? string.Empty;
        return condition.Source switch
        {
            ConditionSources.Header => request.Headers.TryGetValue(key, out var h) ? h : null,
            ConditionSources.Query => request.Query.TryGetValue(key, out var q) ? string.Join(",", q) : null,
            ConditionSources.Route => request.Route.TryGetValue(key, out var r) ? r : null,
            ConditionSources.Form => request.Form is not null && request.Form.TryGetValue(key, out var f) ? string.Join(",", f) : null,
            ConditionSources.Body => request.Body,
            ConditionSources.Json => ResolveJson(context, key),
            ConditionSources.Xml => context.RequestXml is { } xml ? ResolveXml(xml, key) : null,
            ConditionSources.SoapOperation => context.RequestSoap?.Operation,
            _ => null,
        };
    }

    private static string? ResolveXml(System.Xml.Linq.XDocument document, string xpath)
    {
        try
        {
            return Processing.Xml.XmlTools.XPathText(document, xpath);
        }
        catch (System.Xml.XPath.XPathException)
        {
            return null;
        }
    }

    private static string? ResolveJson(ProcessorContext context, string path)
    {
        JsonNode? node = context.RequestJson;
        foreach (var segment in SplitPath(path))
        {
            node = segment switch
            {
                int index when node is JsonArray array => index < array.Count ? array[index] : null,
                string name when node is JsonObject obj => obj[name],
                _ => null,
            };
            if (node is null)
            {
                return null;
            }
        }

        return node switch
        {
            null => null,
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            _ => node.ToJsonString(),
        };
    }

    /// <summary>
    /// Splits "a.b[0].c" into "a", "b", 0, "c". A leading JSONPath root ("$", "$." or "$[0]")
    /// is accepted and ignored, so "$.a.b" and "a.b" point at the same value.
    /// </summary>
    private static IEnumerable<object> SplitPath(string path)
    {
        if (path.StartsWith('$'))
        {
            path = path[1..];
        }

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part;
            var bracket = name.IndexOf('[');
            if (bracket < 0)
            {
                yield return name;
                continue;
            }

            if (bracket > 0)
            {
                yield return name[..bracket];
            }

            foreach (Match m in System.Text.RegularExpressions.Regex.Matches(name[bracket..], @"\[(\d+)\]"))
            {
                yield return int.Parse(m.Groups[1].Value);
            }
        }
    }
}
