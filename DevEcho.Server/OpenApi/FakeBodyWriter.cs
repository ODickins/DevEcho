using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace DevEcho.Server.OpenApi;

/// <summary>
/// Writes a Scriban template that makes a fake body for a schema, as JSON or XML. The template is laid out for reading,
/// since people open it in the flow editor and change it.
/// </summary>
/// <param name="forRequest">An example request (leaves out read-only properties) rather than a response (leaves out write-only ones).</param>
/// <param name="preferExamples">Use the spec's property examples where it has them.</param>
/// <param name="echo">For a property of the outermost object: an expression that reads it from the request, or null.</param>
internal sealed class FakeBodyWriter(bool forRequest, bool preferExamples, Func<string, SchemaShape, string?>? echo = null)
{
    /// <summary>Objects and lists this far in are only written when the schema requires them.</summary>
    private const int DeepEnough = 4;
    private const int MaxDepth = 10;

    /// <summary>Past this many properties, only the outermost object goes on, so a huge schema doesn't make a huge template.</summary>
    private const int ManyProperties = 250;
    private const int MaxMinItems = 20;

    private readonly List<HashSet<string>> _inside = [];
    private int _properties;
    private int _loops;

    public string Json(IOpenApiSchema? schema, string? name = null)
    {
        var shape = SchemaShape.From(schema);
        var output = new StringBuilder();
        WriteJson(output, shape, name, null, 0);
        return output.ToString();
    }

    public string Xml(IOpenApiSchema? schema, string? fallbackName)
    {
        var shape = SchemaShape.From(schema);
        var output = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        if (shape is not null)
        {
            WriteXml(output, shape, shape.Xml?.Name ?? shape.References.FirstOrDefault() ?? fallbackName ?? "response", null, 0, root: true);
        }

        return output.ToString().TrimEnd('\n');
    }

    /// <summary>A single value as text: a header, a query value, a text/plain body.</summary>
    public string Text(IOpenApiSchema? schema, string? name)
    {
        var shape = SchemaShape.From(schema);
        while (shape is { Type: JsonSchemaType.Array })
        {
            shape = SchemaShape.From(shape.Items);
        }

        return shape is null || !shape.IsScalar ? FakeValue.Text("fake.word").ToText() : FakeValues.For(shape, name, null, preferExamples).ToText();
    }

    private void WriteJson(StringBuilder output, SchemaShape? shape, string? name, string? owner, int depth)
    {
        switch (shape?.Type)
        {
            case null:
            case not null when shape.IsLeftOut:
                output.Append("null");
                break;
            case JsonSchemaType.Object:
                WriteObject(output, shape, name, depth);
                break;
            case JsonSchemaType.Array:
                WriteArray(output, shape, name, depth);
                break;
            case JsonSchemaType.Null when shape.Enum is null && shape.Const is null:
                // "Anything goes": the example if there is one, else an empty object.
                output.Append(shape.Example is { } anything ? Literal(anything, depth) : "{}");
                break;
            default:
                output.Append(FakeValues.For(shape, name, owner, preferExamples).ToJson());
                break;
        }
    }

    private void WriteObject(StringBuilder output, SchemaShape shape, string? name, int depth)
    {
        if (preferExamples && depth > 0 && shape.Example is JsonObject example)
        {
            output.Append(Literal(example, depth));
            return;
        }

        var lines = new List<string>();
        _inside.Add(shape.References);
        var owner = shape.References.FirstOrDefault() ?? shape.Title ?? name;
        var properties = Properties(shape, depth).ToList();
        foreach (var (key, property) in properties)
        {
            var value = new StringBuilder();
            if (shape.Discriminators.TryGetValue(key, out var kind) && property.Type is JsonSchemaType.String or JsonSchemaType.Null)
            {
                value.Append(FakeValue.Fixed(kind).ToJson());
            }
            else if (depth == 0 && Summary(key, property, properties) is { } summary)
            {
                value.Append(summary);
            }
            else if (depth == 0 && property.IsScalar && echo?.Invoke(key, property) is { } source)
            {
                value.Append(Echoed(source, property, FakeValues.For(property, key, owner, preferExamples)));
            }
            else
            {
                WriteJson(value, property, key, owner, depth + 1);
            }

            lines.Add($"{FakeValues.EscapeTemplate(FakeValues.ToJson(JsonValue.Create(key)))}: {value}");
        }

        if (lines.Count == 0 && SchemaShape.From(shape.AdditionalProperties) is { } entry && depth < MaxDepth && !IsInsideItself(entry))
        {
            // A dictionary: any key, values of one kind.
            foreach (var key in new[] { "key1", "key2" })
            {
                var value = new StringBuilder();
                WriteJson(value, entry, name, owner, depth + 1);
                lines.Add($"\"{key}\": {value}");
            }
        }

        _inside.RemoveAt(_inside.Count - 1);
        if (lines.Count == 0)
        {
            output.Append("{}");
            return;
        }

        var pad = Pad(depth + 1);
        output.Append("{\n").Append(string.Join(",\n", lines.Select(l => pad + l))).Append('\n').Append(Pad(depth)).Append('}');
    }

    private void WriteArray(StringBuilder output, SchemaShape shape, string? name, int depth)
    {
        if (preferExamples && shape.Example is JsonArray example)
        {
            output.Append(Literal(example, depth));
            return;
        }

        var item = SchemaShape.From(shape.Items);
        var count = Count(shape, depth);
        if (item is null || count == 0 || depth >= MaxDepth || IsInsideItself(item))
        {
            output.Append("[]");
            return;
        }

        var itemName = Singular(name);
        if (item.IsScalar)
        {
            var value = FakeValues.For(item, itemName, null, preferExamples);
            // The same fixed value over and over adds nothing.
            output.Append('[').Append(string.Join(", ", Enumerable.Repeat(value.ToJson(), value.Expression is null ? Math.Max(1, shape.MinItems ?? 1) : count))).Append(']');
            return;
        }

        var body = new StringBuilder();
        var index = LoopVariable();
        WriteJson(body, item, itemName, null, depth + 1);
        _loops--;
        var pad = Pad(depth);
        output.Append("[\n")
            .Append(pad).Append("{{~ for ").Append(index).Append(" in 1..").Append(count).Append(" ~}}\n")
            .Append(Pad(depth + 1)).Append(body).Append("{{ if !for.last }},{{ end }}\n")
            .Append(pad).Append("{{~ end ~}}\n")
            .Append(pad).Append(']');
    }

    /// <summary>
    /// The properties to write: not the ones that only travel the other way, and not an optional one that would put a
    /// schema inside itself again.
    /// </summary>
    private IEnumerable<(string Name, SchemaShape Shape)> Properties(SchemaShape owner, int depth)
    {
        foreach (var (name, schema) in owner.Properties)
        {
            if (forRequest ? schema.ReadOnly : schema.WriteOnly)
            {
                continue;
            }

            if (SchemaShape.From(schema) is not { } shape)
            {
                continue; // Points at something the spec doesn't have.
            }

            var required = owner.Required.Contains(name);
            var crowded = depth > 0 && _properties >= ManyProperties;
            if (!required && (crowded || (!shape.IsScalar && depth >= DeepEnough) || IsInsideItself(shape)))
            {
                continue;
            }

            _properties++;
            // Required, but it never ends or there's too much already: it's there, with nothing in it.
            yield return (name, !shape.IsScalar && (crowded || depth >= MaxDepth || IsInsideItself(shape)) ? shape.Emptied() : shape);
        }
    }

    private bool IsInsideItself(SchemaShape shape) => shape.References.Count > 0 && _inside.Any(outer => outer.Overlaps(shape.References));

    /// <summary>In a page of results: "total" counts the items we wrote, and there are no more pages.</summary>
    private static string? Summary(string name, SchemaShape shape, List<(string Name, SchemaShape Shape)> siblings)
    {
        if (siblings.Where(s => s.Shape.Type == JsonSchemaType.Array).Take(2).ToList() is not [var list])
        {
            return null;
        }

        return (FakeValues.NormalizeName(name), shape.Type) switch
        {
            ("total" or "count" or "totalcount" or "totalitems" or "totalresults" or "totalrecords" or "totalelements", JsonSchemaType.Integer)
                => Count(list.Shape, 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ("totalpages" or "pagecount", JsonSchemaType.Integer) => "1",
            ("hasmore" or "hasnext" or "hasnextpage" or "hasprevious" or "haspreviouspage", JsonSchemaType.Boolean) => "false",
            _ => null,
        };
    }

    private static int Count(SchemaShape array, int depth)
    {
        var count = Math.Max(depth == 0 ? 3 : 2, Math.Min(array.MinItems ?? 0, MaxMinItems));
        return Math.Min(count, array.MaxItems ?? count);
    }

    /// <summary>What the caller sent, or fake data when they didn't.</summary>
    private static string Echoed(string source, SchemaShape shape, FakeValue fallback)
    {
        var other = fallback.Expression is { } expression ? FakeValues.Group(expression) : FakeValues.ToJson(fallback.Literal);
        return $"{{{{ ({source} ?? {other}) | to_json }}}}";
    }

    private void WriteXml(StringBuilder output, SchemaShape shape, string name, string? owner, int depth, bool root = false)
    {
        var pad = Pad(depth);
        var element = ElementName(shape.Xml, name);
        if (shape.Type == JsonSchemaType.Array)
        {
            WriteXmlArray(output, shape, element, depth, root);
            return;
        }

        if (shape.Type != JsonSchemaType.Object)
        {
            var text = shape.Type == JsonSchemaType.Null && shape.Enum is null && shape.Const is null
                ? string.Empty
                : FakeValues.For(shape, name, owner, preferExamples).ToXml();
            output.Append($"{pad}<{element}{Namespace(shape.Xml)}>{text}</{element}>\n");
            return;
        }

        _inside.Add(shape.References);
        var self = shape.References.FirstOrDefault() ?? name;
        var attributes = new StringBuilder(Namespace(shape.Xml));
        var children = new StringBuilder();
        foreach (var (key, property) in Properties(shape, depth))
        {
            if (property.Xml?.NodeType == OpenApiXmlNodeType.Attribute && property.IsScalar)
            {
                attributes.Append($" {ElementName(property.Xml, key)}=\"{FakeValues.For(property, key, self, preferExamples).ToXml()}\"");
            }
            else
            {
                WriteXml(children, property, key, self, depth + 1);
            }
        }

        _inside.RemoveAt(_inside.Count - 1);
        output.Append(children.Length == 0
            ? $"{pad}<{element}{attributes} />\n"
            : $"{pad}<{element}{attributes}>\n{children}{pad}</{element}>\n");
    }

    private void WriteXmlArray(StringBuilder output, SchemaShape shape, string element, int depth, bool root)
    {
        // Without a wrapper the items sit directly in the parent; the outermost array always needs one.
        var wrapped = root || shape.Xml?.NodeType == OpenApiXmlNodeType.Element;
        var item = SchemaShape.From(shape.Items);
        var count = Count(shape, depth);
        var pad = Pad(depth);
        if (wrapped)
        {
            output.Append($"{pad}<{element}{Namespace(shape.Xml)}>\n");
        }

        if (item is not null && count > 0 && depth < MaxDepth && !IsInsideItself(item))
        {
            var inner = wrapped ? depth + 1 : depth;
            var name = item.Xml?.Name ?? (root ? item.References.FirstOrDefault() ?? "item" : element);
            var index = LoopVariable();
            output.Append($"{Pad(inner)}{{{{~ for {index} in 1..{count} ~}}}}\n");
            WriteXml(output, item, name, null, inner);
            output.Append($"{Pad(inner)}{{{{~ end ~}}}}\n");
            _loops--;
        }

        if (wrapped)
        {
            output.Append($"{pad}</{element}>\n");
        }
    }

    private static string ElementName(OpenApiXml? xml, string fallback)
    {
        var name = System.Xml.XmlConvert.EncodeLocalName(string.IsNullOrWhiteSpace(xml?.Name) ? fallback : xml.Name.Trim()) ?? fallback;
        return xml is { Prefix: { Length: > 0 } prefix, Namespace: not null } ? $"{prefix}:{name}" : name;
    }

    private static string Namespace(OpenApiXml? xml) => xml?.Namespace is { } uri && xml.NodeType != OpenApiXmlNodeType.Attribute
        ? $" xmlns{(xml.Prefix is { Length: > 0 } prefix ? ":" + prefix : "")}=\"{FakeValues.EscapeTemplate(System.Security.SecurityElement.Escape(uri.OriginalString) ?? "")}\""
        : string.Empty;

    /// <summary>JSON from the spec, laid out to sit at this depth.</summary>
    public static string Literal(JsonNode? node, int depth = 0) =>
        FakeValues.EscapeTemplate(FakeValues.ToJson(node, indented: true).ReplaceLineEndings("\n").Replace("\n", "\n" + Pad(depth), StringComparison.Ordinal));

    private string LoopVariable() => _loops++ is 0 ? "i" : $"i{_loops}";

    private static string Pad(int depth) => new(' ', depth * 2);

    /// <summary>"emails" holds an "email", so the items' data can be guessed too.</summary>
    private static string? Singular(string? name) =>
        name is { Length: > 3 } && name.EndsWith('s') && !name.EndsWith("ss", StringComparison.Ordinal)
            ? name.EndsWith("ies", StringComparison.Ordinal) ? name[..^3] + "y" : name[..^1]
            : name;
}
