using System.Globalization;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace DevEcho.Server.OpenApi;

/// <summary>Reads a spec's JSON or YAML as JSON. Specs come from other people, so what they can make us build is limited.</summary>
internal static class SpecText
{
    /// <summary>The same nesting System.Text.Json allows.</summary>
    private const int MaxDepth = 64;

    /// <summary>
    /// A YAML alias repeats what it points to, so a short text can stand for billions of values. Real specs hardly use
    /// them; one may get this much larger than its text, on top of <see cref="FreeSize"/>.
    /// </summary>
    private const int MaxGrowth = 20;
    private const long FreeSize = 1_000_000;

    /// <summary>What a value weighs besides its text.</summary>
    private const int ValueSize = 16;

    /// <param name="size">How large it is once read, in characters.</param>
    public static JsonNode? Read(string text, out long size)
    {
        size = text.Length;
        text = text.TrimStart('\uFEFF');
        if (text.AsSpan().TrimStart().StartsWith("{"))
        {
            return JsonNode.Parse(text);
        }

        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        var most = FreeSize + (long)MaxGrowth * text.Length;
        var left = most;
        var node = stream.Documents.Count == 0 ? null : FromYaml(stream.Documents[0].RootNode, 0, ref left);
        size = Math.Max(size, most - left);
        return node;
    }

    /// <summary>YAML to JSON, giving plain scalars their natural type (true, 42, null) as YAML does.</summary>
    private static JsonNode? FromYaml(YamlNode node, int depth, ref long left)
    {
        // Also how an alias inside its own anchor ends, which would otherwise go on forever.
        if (depth > MaxDepth)
        {
            throw new ProcessorException($"it is nested more than {MaxDepth} levels deep.");
        }

        left -= ValueSize + ((node as YamlScalarNode)?.Value?.Length ?? 0);
        if (left < 0)
        {
            throw new ProcessorException("its YAML aliases repeat too much.");
        }

        switch (node)
        {
            case YamlMappingNode map:
                var obj = new JsonObject();
                foreach (var (key, value) in map.Children)
                {
                    obj[(key as YamlScalarNode)?.Value ?? string.Empty] = FromYaml(value, depth + 1, ref left);
                }

                return obj;
            case YamlSequenceNode list:
                var array = new JsonArray();
                foreach (var item in list.Children)
                {
                    array.Add(FromYaml(item, depth + 1, ref left));
                }

                return array;
            case YamlScalarNode scalar:
                return FromScalar(scalar);
            default:
                return null;
        }
    }

    private static JsonValue? FromScalar(YamlScalarNode scalar)
    {
        var text = scalar.Value ?? string.Empty;
        if (scalar.Style != ScalarStyle.Plain)
        {
            return JsonValue.Create(text);
        }

        return text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => JsonValue.Create(true),
            "false" or "False" or "FALSE" => JsonValue.Create(false),
            _ when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) => JsonValue.Create(whole),
            _ when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) => JsonValue.Create(number),
            _ => JsonValue.Create(text),
        };
    }
}
