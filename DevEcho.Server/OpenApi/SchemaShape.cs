using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace DevEcho.Server.OpenApi;

/// <summary>
/// A schema boiled down to what we need to make data for it: references followed, allOf merged,
/// and the first real choice of oneOf / anyOf taken.
/// </summary>
internal sealed class SchemaShape
{
    private const int MaxNesting = 25;

    /// <summary>Endpoints share schemas, and big specs ask for the same one thousands of times. Gone when the spec is.</summary>
    private static readonly ConditionalWeakTable<IOpenApiSchema, SchemaShape> Known = [];

    private JsonSchemaType _types;
    private string? _name;

    public string? Format { get; private set; }
    public string? Pattern { get; private set; }
    public string? Title { get; private set; }
    public IList<JsonNode>? Enum { get; private set; }
    public JsonNode? Const { get; private set; }
    public JsonNode? Example { get; private set; }
    public JsonNode? Default { get; private set; }
    public decimal? Minimum { get; private set; }
    public decimal? Maximum { get; private set; }
    public bool MinimumExcluded { get; private set; }
    public bool MaximumExcluded { get; private set; }
    public decimal? MultipleOf { get; private set; }
    public int? MinLength { get; private set; }
    public int? MaxLength { get; private set; }
    public int? MinItems { get; private set; }
    public int? MaxItems { get; private set; }
    public IOpenApiSchema? Items { get; private set; }
    public IOpenApiSchema? AdditionalProperties { get; private set; }
    public OpenApiXml? Xml { get; private set; }
    public HashSet<string> Required { get; } = new(StringComparer.Ordinal);

    /// <summary>Properties in the order the spec has them, base schemas first.</summary>
    public List<KeyValuePair<string, IOpenApiSchema>> Properties { get; } = [];

    /// <summary>Names of the component schemas this came from, to spot a schema inside itself.</summary>
    public HashSet<string> References { get; } = new(StringComparer.Ordinal);

    /// <summary>Discriminator values to write as they are, such as petType: "cat" when we chose the Cat schema.</summary>
    public Dictionary<string, string> Discriminators { get; } = new(StringComparer.Ordinal);

    /// <summary>One type to make. 3.1 allows several: null never wins, and a number that may also be text (as .NET writes them) is a number.</summary>
    public JsonSchemaType Type
    {
        get
        {
            foreach (var type in (ReadOnlySpan<JsonSchemaType>)
                     [JsonSchemaType.Object, JsonSchemaType.Array, JsonSchemaType.Integer, JsonSchemaType.Number, JsonSchemaType.String, JsonSchemaType.Boolean])
            {
                if (_types.HasFlag(type))
                {
                    return type;
                }
            }

            return Properties.Count > 0 || AdditionalProperties is not null ? JsonSchemaType.Object
                : Items is not null ? JsonSchemaType.Array
                : Format is not null || Pattern is not null || MinLength is not null || MaxLength is not null ? JsonSchemaType.String
                : Minimum is not null || Maximum is not null ? JsonSchemaType.Number
                : JsonSchemaType.Null;
        }
    }

    public bool IsScalar => Type is JsonSchemaType.String or JsonSchemaType.Integer or JsonSchemaType.Number or JsonSchemaType.Boolean;

    /// <summary>The same kind of value with nothing in it, for a schema that would otherwise never end.</summary>
    public SchemaShape Emptied() => new() { _types = Type, MaxItems = 0, Xml = Xml, IsLeftOut = _types.HasFlag(JsonSchemaType.Null) };

    /// <summary>Emptied, and null is allowed: that fits the schema where an object with nothing in it may not.</summary>
    public bool IsLeftOut { get; private init; }

    public static SchemaShape? From(IOpenApiSchema? schema)
    {
        if (schema is null or OpenApiSchemaReference { RecursiveTarget: null })
        {
            return null;
        }

        return Known.GetValue(schema, static s =>
        {
            var shape = new SchemaShape();
            shape.Add(s, 0);
            return shape;
        });
    }

    private void Add(IOpenApiSchema schema, int nesting)
    {
        if (nesting > MaxNesting || schema is OpenApiSchemaReference { RecursiveTarget: null })
        {
            return;
        }

        if (schema is OpenApiSchemaReference { Reference.Id: { Length: > 0 } id } && !References.Add(id))
        {
            return; // Already merged, or a schema that extends itself.
        }

        _name ??= (schema as OpenApiSchemaReference)?.Reference.Id;
        if (schema.Discriminator is { PropertyName: { Length: > 0 } kind } discriminator && schema.OneOf is not { Count: > 0 }
            && schema.AnyOf is not { Count: > 0 } && _name is not null)
        {
            // Cat extends Pet, and Pet says petType tells them apart: a Cat has petType "Cat".
            Discriminators.TryAdd(kind, MappedName(discriminator, _name));
        }

        if (_types == 0 && schema.Type is { } type)
        {
            _types = type;
        }

        Format ??= NullIfEmpty(schema.Format);
        Pattern ??= NullIfEmpty(schema.Pattern);
        Title ??= NullIfEmpty(schema.Title);
        Enum ??= schema.Enum is { Count: > 0 } values ? values : null;
        Const ??= schema.Const is { } constant ? JsonValue.Create(constant) : null;
        Example ??= ExampleOf(schema);
        Default ??= schema.Default;
        if (Minimum is null && (Number(schema.ExclusiveMinimum) ?? Number(schema.Minimum)) is { } min)
        {
            (Minimum, MinimumExcluded) = (min, schema.ExclusiveMinimum is not null);
        }

        if (Maximum is null && (Number(schema.ExclusiveMaximum) ?? Number(schema.Maximum)) is { } max)
        {
            (Maximum, MaximumExcluded) = (max, schema.ExclusiveMaximum is not null);
        }

        MultipleOf ??= schema.MultipleOf is > 0 ? schema.MultipleOf : null;
        MinLength ??= schema.MinLength;
        MaxLength ??= schema.MaxLength;
        MinItems ??= schema.MinItems;
        MaxItems ??= schema.MaxItems;
        Items ??= schema.Items;
        AdditionalProperties ??= schema.AdditionalProperties;
        Xml ??= schema.Xml;
        Required.UnionWith(schema.Required ?? new HashSet<string>());

        foreach (var part in schema.AllOf ?? [])
        {
            Add(part, nesting + 1);
        }

        foreach (var (name, property) in schema.Properties ?? new Dictionary<string, IOpenApiSchema>())
        {
            // A schema that extends another can narrow a property it inherits; the narrower one wins.
            var index = Properties.FindIndex(p => p.Key == name);
            if (index >= 0)
            {
                Properties[index] = new(name, property);
            }
            else
            {
                Properties.Add(new(name, property));
            }
        }

        foreach (var choices in new[] { schema.OneOf, schema.AnyOf })
        {
            if (choices?.FirstOrDefault(IsReal) is { } choice)
            {
                if (schema.Discriminator is { PropertyName: { Length: > 0 } property } choose && choice is OpenApiSchemaReference { Reference.Id: { } choiceId })
                {
                    Discriminators.TryAdd(property, MappedName(choose, choiceId));
                }

                Add(choice, nesting + 1);
            }
        }
    }

    /// <summary>Not just "or null", and not a reference to something that isn't there.</summary>
    private static bool IsReal(IOpenApiSchema schema) =>
        schema is OpenApiSchemaReference reference ? reference.RecursiveTarget is not null : schema.Type is not JsonSchemaType.Null;

    /// <summary>3.1's "examples", or the single "example" older specs have.</summary>
    private static JsonNode? ExampleOf(IOpenApiSchema schema)
    {
        // The library marks Example obsolete because 3.1 replaced it, but it's the only place it keeps a 2.0 or 3.0 example.
#pragma warning disable CS0618
        return schema.Example ?? schema.Examples?.FirstOrDefault(e => e is not null);
#pragma warning restore CS0618
    }

    /// <summary>The discriminator value for a schema: its key in the mapping, else the schema's own name.</summary>
    private static string MappedName(OpenApiDiscriminator discriminator, string schemaName) =>
        discriminator.Mapping?.FirstOrDefault(m => m.Value.Reference.Id == schemaName).Key ?? schemaName;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static decimal? Number(string? value) =>
        decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
}
