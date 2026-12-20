using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DevEcho.Server.Processing.Processors;

public sealed class TransformJsonSettings
{
    public string Source { get; set; } = "request";
    public string? SourceTemplate { get; set; }
    public string Language { get; set; } = "jmespath";
    public string Expression { get; set; } = string.Empty;
    public bool FirstMatch { get; set; }
    public string Output { get; set; } = "body";
    public string SaveAs { get; set; } = "transformed";
}

/// <summary>Reshapes JSON with a JMESPath or JSONPath expression, so simple mapping needs no Scriban.</summary>
public sealed class TransformJsonProcessor(ScribanRenderer renderer) : Processor<TransformJsonSettings>
{
    public const string TypeName = "transform-json";
    private static readonly DevLab.JmesPath.JmesPath JmesPath = new();

    public override string Type => TypeName;
    public override string Name => "Transform JSON";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Reshapes JSON with JMESPath or JSONPath, into the response body or vars.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("source", "Take JSON from", ["request=The request body", "response=The response body so far", "template=A Scriban template"]),
        Field.Template("sourceTemplate", "Source template", "{{ to_json vars.webhook.json }}", "Scriban that renders JSON.", "source=template"),
        Field.Select("language", "Language", ["jmespath=JMESPath (reshape)", "jsonpath=JSONPath (select)"]),
        Field.Code("expression", "Expression", "",
            "JMESPath example: { id: order.id, total: sum(order.lines[].price) }. JSONPath example: $.order.lines[?(@.price > 10)].name") with { Required = true },
        Field.Switch("firstMatch", "Only the first match", false, "Off: JSONPath gives a list of every match.", "language=jsonpath"),
        Field.Select("output", "Put the result in", ["body=The response body", "vars=vars only"]),
        Field.SaveAs("transformed", "Also saved as vars.<name>, so later templates can use it."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, TransformJsonSettings settings, CancellationToken cancellationToken)
    {
        var (text, from) = settings.Source switch
        {
            "response" => (context.Response.Body ?? string.Empty, "the response body"),
            "template" => (renderer.Render(settings.SourceTemplate ?? string.Empty, context), "the source template"),
            _ => (context.Request.Body, "the request body"),
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ProcessorException($"There's no JSON to transform: {from} is empty.");
        }

        string result;
        try
        {
            result = Transform(text, settings.Language, settings.Expression, settings.FirstMatch);
        }
        catch (JsonException ex)
        {
            throw new ProcessorException($"{char.ToUpperInvariant(from[0])}{from[1..]} isn't valid JSON: {ex.Message}");
        }
        catch (Exception ex) when (ex is not ProcessorException and not OperationCanceledException)
        {
            throw new ProcessorException($"The expression doesn't work: {ex.Message}");
        }

        var name = settings.SaveAs?.Trim();
        if (!string.IsNullOrEmpty(name))
        {
            context.Variables[name] = ScribanRenderer.ParseJson(result);
        }

        if (settings.Output == "body")
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.SetBody(result);
        }

        context.StepNote = $"{(settings.Language == "jsonpath" ? "JSONPath" : "JMESPath")} on {from}: {result.Length:N0} characters"
            + (settings.Output == "body" ? " into the body" : string.Empty) + (string.IsNullOrEmpty(name) ? string.Empty : $", saved as vars.{name}");
        return Task.CompletedTask;
    }

    /// <summary>Runs the expression and returns the result as indented JSON.</summary>
    public static string Transform(string json, string language, string expression, bool firstMatch)
    {
        if (language == "jsonpath")
        {
            var token = JToken.Parse(json);
            var matches = token.SelectTokens(expression.Trim()).ToList();
            JToken output = firstMatch ? matches.FirstOrDefault() ?? JValue.CreateNull() : new JArray(matches);
            return output.ToString(Formatting.Indented);
        }

        JToken.Parse(json); // Says clearly when the input isn't JSON.
        var raw = JmesPath.Transform(json, expression.Trim());
        return JToken.Parse(raw).ToString(Formatting.Indented);
    }

    /// <summary>Null when the expression parses; otherwise why not. Used when saving.</summary>
    public static string? Check(string language, string expression)
    {
        try
        {
            if (language == "jsonpath")
            {
                new JObject().SelectTokens(expression.Trim()).ToList();
            }
            else
            {
                JmesPath.Parse(expression.Trim());
            }

            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"This expression doesn't parse: {ex.Message}";
        }
    }
}
