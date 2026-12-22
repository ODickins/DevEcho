using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class GraphQlOperationSetting
{
    public string Operation { get; set; } = "*";
    public string? When { get; set; }
    public string? Data { get; set; }
    public string? Error { get; set; }
}

public sealed class GraphQlSettings
{
    public List<GraphQlOperationSetting> Operations { get; set; } = [];
    public string NoMatch { get; set; } = "error";
}

/// <summary>Answers GraphQL requests: matches the operation name (and optionally its variables) and wraps the answer in data or errors.</summary>
public sealed partial class GraphQlProcessor(ScribanRenderer renderer) : Processor<GraphQlSettings>
{
    public const string TypeName = "graphql";

    public override string Type => TypeName;
    public override string Name => "GraphQL";
    public override string Category => ProcessorCategories.Protocols;
    public override bool IsBodyWriter => true;
    public override string Description => "Answers GraphQL queries and mutations by operation name and variables, in the { data, errors } shape.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("operations", "Operations", ProcessorFieldKinds.Rows,
            new JsonArray(new JsonObject
            {
                ["operation"] = "*", ["when"] = "",
                ["data"] = "{ \"item\": { \"id\": {{ to_json vars.graphql.variables.id }}, \"name\": \"Name\" } }", ["error"] = "",
            }),
            "The first row that fits answers. Operation is the operation name, or * for any. When is an optional Scriban expression such as "
            + "vars.graphql.variables.id == \"1\". Data is a Scriban template that renders JSON for \"data\". Error, when set, answers with that error message instead.",
            Columns:
            [
                Field.Text("operation", "Operation", "*"),
                new("when", "When (expression)", ProcessorFieldKinds.Expression, JsonValue.Create("")),
                Field.ScribanBlock("data", "Data (Scriban JSON)", ""),
                Field.ScribanLine("error", "Error message", ""),
            ]) with { Required = true },
        Field.Select("noMatch", "When no row fits", ["error=Answer with a GraphQL error", "null=Answer with data: null"]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, GraphQlSettings settings, CancellationToken cancellationToken)
    {
        var requests = ReadRequests(context, out var batched);
        var answers = new JsonArray();
        var notes = new List<string>();
        foreach (var request in requests)
        {
            answers.Add(Answer(context, settings, request, notes));
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(batched ? answers.ToJsonString() : answers[0]!.ToJsonString());
        context.StepNote = string.Join("; ", notes);
        return Task.CompletedTask;
    }

    private JsonObject Answer(ProcessorContext context, GraphQlSettings settings, GraphQlRequest request, List<string> notes)
    {
        context.Variables["graphql"] = new ScriptObject
        {
            ["operation_name"] = request.OperationName,
            ["operation_type"] = request.OperationType,
            ["query"] = request.Query,
            ["variables"] = ScribanRenderer.FromJsonNode(request.Variables) ?? new ScriptObject(),
        };

        var label = request.OperationName ?? "(anonymous)";
        for (var i = 0; i < settings.Operations.Count; i++)
        {
            var row = settings.Operations[i];
            var wanted = string.IsNullOrWhiteSpace(row.Operation) ? "*" : row.Operation.Trim();
            if (wanted != "*" && !string.Equals(wanted, request.OperationName, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.When) && !IsTrue(renderer.Evaluate(row.When, context)))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.Error))
            {
                notes.Add($"{label}: row {i + 1}, error");
                return Error(renderer.Render(row.Error, context), request);
            }

            var text = renderer.Render(row.Data ?? "null", context);
            JsonNode? data;
            try
            {
                data = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new ProcessorException($"Row {i + 1}'s Data isn't valid JSON after rendering: {ex.Message}");
            }

            notes.Add($"{label}: row {i + 1}");
            return new JsonObject { ["data"] = data };
        }

        notes.Add($"{label}: no row fits");
        return settings.NoMatch == "null"
            ? new JsonObject { ["data"] = null }
            : Error($"We have no mock for {request.OperationType} {label}.", request);
    }

    private static JsonObject Error(string message, GraphQlRequest request) => new()
    {
        ["errors"] = new JsonArray(new JsonObject
        {
            ["message"] = message,
            ["path"] = request.OperationName is null ? null : new JsonArray(request.OperationName),
            ["extensions"] = new JsonObject { ["code"] = "MOCKED_ERROR" },
        }),
        ["data"] = null,
    };

    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0 && s != "false",
        _ => true,
    };

    private sealed record GraphQlRequest(string Query, string? OperationName, string OperationType, JsonNode? Variables);

    /// <summary>
    /// GraphQL over HTTP: POST with JSON { query, operationName, variables } (or a list of them), POST application/graphql,
    /// or GET with query, operationName and variables in the query string.
    /// </summary>
    private static List<GraphQlRequest> ReadRequests(ProcessorContext context, out bool batched)
    {
        batched = false;
        var http = context.Request;
        if (http.Method == "GET" || string.IsNullOrWhiteSpace(http.Body))
        {
            var query = http.Query.GetValueOrDefault("query")?.FirstOrDefault() ?? string.Empty;
            var name = http.Query.GetValueOrDefault("operationName")?.FirstOrDefault();
            JsonNode? variables = null;
            if (http.Query.GetValueOrDefault("variables")?.FirstOrDefault() is { Length: > 0 } text)
            {
                try
                {
                    variables = JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    throw new ProcessorException("The variables query parameter isn't valid JSON.");
                }
            }

            return [Build(query, name, variables)];
        }

        if (http.ContentType?.StartsWith("application/graphql", StringComparison.OrdinalIgnoreCase) == true)
        {
            return [Build(http.Body, null, null)];
        }

        var json = context.RequestJson ?? throw new ProcessorException("The body isn't JSON. Send { \"query\": \"...\", \"variables\": { } }.");
        if (json is JsonArray list)
        {
            batched = true;
            var items = list.OfType<JsonObject>().Select(FromJson).ToList();
            return items.Count == 0 ? throw new ProcessorException("The batch is empty.") : items;
        }

        return json is JsonObject obj ? [FromJson(obj)] : throw new ProcessorException("The body isn't a GraphQL request object.");
    }

    private static GraphQlRequest FromJson(JsonObject obj) =>
        Build(obj["query"]?.GetValueKind() == JsonValueKind.String ? (string)obj["query"]! : string.Empty,
            obj["operationName"]?.GetValueKind() == JsonValueKind.String ? (string)obj["operationName"]! : null,
            obj["variables"]?.DeepClone());

    private static GraphQlRequest Build(string query, string? operationName, JsonNode? variables)
    {
        var operations = OperationPattern().Matches(query);
        var type = "query";
        if (!string.IsNullOrWhiteSpace(operationName))
        {
            var named = operations.FirstOrDefault(m => m.Groups[2].Value == operationName);
            type = named?.Groups[1].Value ?? type;
        }
        else if (operations.Count > 0)
        {
            type = operations[0].Groups[1].Value;
            operationName = operations[0].Groups[2].Success && operations[0].Groups[2].Length > 0 ? operations[0].Groups[2].Value : null;
        }

        return new GraphQlRequest(query, string.IsNullOrWhiteSpace(operationName) ? null : operationName.Trim(), type, variables is JsonObject ? variables : new JsonObject());
    }

    [GeneratedRegex(@"\b(query|mutation|subscription)\b\s*([_A-Za-z][_0-9A-Za-z]*)?", RegexOptions.None, 250)]
    private static partial Regex OperationPattern();
}
