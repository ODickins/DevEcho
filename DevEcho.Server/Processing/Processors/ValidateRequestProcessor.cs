using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using DevEcho.Server.OpenApi;
using DevEcho.Server.Processing.Xml;
using Json.Schema;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class ValidateRequestSettings
{
    public string Mode { get; set; } = "jsonSchema";
    public string? RequiredHeaders { get; set; }
    public string? Schema { get; set; }
    public string? OpenApi { get; set; }
    public string? XmlSchema { get; set; }
    /// <summary>"body" answers with FailureBody; "soapFault" answers a SOAP fault in the request's SOAP version.</summary>
    public string FailureFormat { get; set; } = "body";
    /// <summary>"stop" answers with FailureStatus; "continue" carries on. Older flows saved "400" or "422" here.</summary>
    public string OnFailure { get; set; } = "stop";
    public int? FailureStatus { get; set; }
    public string? FailureBody { get; set; }
}

/// <summary>Checks the request against a JSON schema or an OpenAPI description, and answers with the failure status you pick when it fails.</summary>
public sealed class ValidateRequestProcessor(ScribanRenderer renderer) : Processor<ValidateRequestSettings>
{
    public const string TypeName = "validate-request";
    private static readonly ConcurrentDictionary<string, JsonSchema> Schemas = new();
    private static readonly ConcurrentDictionary<string, XmlSchemaSet> XmlSchemas = new();

    public override string Type => TypeName;
    public override string Name => "Validate request";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Checks the request against a JSON schema, an OpenAPI description or an XML schema (XSD), and answers with an error status if it fails.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("mode", "Check against", ["jsonSchema=JSON schema", "openApi=OpenAPI description", "xmlSchema=XML / SOAP (XSD)", "headers=Required headers only"]),
        Field.Text("requiredHeaders", "Required headers", "", "Comma separated, e.g. Authorization, Content-Type."),
        Field.Code("schema", "Schema", "{\n  \"type\": \"object\",\n  \"required\": []\n}", "A JSON schema for the request body.", "mode=jsonSchema"),
        Field.Code("openApi", "OpenAPI description", "",
            "Paste an OpenAPI 3 document (JSON or YAML). The operation for this request's method and path is used: its required parameters and its JSON request body schema.",
            "mode=openApi"),
        Field.Code("xmlSchema", "XML schema (XSD)", "",
            "The body must be well-formed XML. Paste an XSD to check it too; for a SOAP envelope we check each element inside the Body.",
            "mode=xmlSchema"),
        Field.Select("failureFormat", "Failure answer", ["body=The failure body below", "soapFault=A SOAP fault (1.1 or 1.2, matching the request)"],
            "mode=xmlSchema"),
        Field.Select("onFailure", "On failure", ["stop=Stop and answer with an error", "continue=Carry on, save errors in vars.validation"]),
        Field.Number("failureStatus", "Failure status code", 400, 400, 599, "Any 4xx or 5xx code, e.g. 400 or 422.", "onFailure=stop|400|422"),
        Field.Template("failureBody", "Failure body", "{\n  \"error\": \"Invalid request\",\n  \"details\": {{ validation.errors | to_json }}\n}",
            "Sees validation.errors (a list of messages).", "onFailure=stop|400|422"),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ValidateRequestSettings settings, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        foreach (var header in (settings.RequiredHeaders ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!context.Request.Headers.TryGetValue(header.ToLowerInvariant(), out var value) || string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"Missing header {header}");
            }
        }

        switch (settings.Mode)
        {
            case "jsonSchema" when !string.IsNullOrWhiteSpace(settings.Schema):
                ValidateBody(context, GetSchema(settings.Schema), errors);
                break;
            case "openApi" when !string.IsNullOrWhiteSpace(settings.OpenApi):
                ValidateOpenApi(context, settings.OpenApi, errors);
                break;
            case "xmlSchema":
                ValidateXml(context, settings.XmlSchema, errors);
                break;
        }

        var validation = new ScriptObject { ["valid"] = errors.Count == 0, ["errors"] = new ScriptArray(errors) };
        context.Variables["validation"] = validation;
        if (errors.Count == 0)
        {
            context.StepNote = "Request is valid";
            return Task.CompletedTask;
        }

        if (settings.OnFailure == "continue")
        {
            context.StepNote = $"{errors.Count} problem(s), saved in vars.validation";
            return Task.CompletedTask;
        }

        var status = settings.FailureStatus
            ?? (int.TryParse(settings.OnFailure, out var legacy) ? legacy : StatusCodes.Status400BadRequest);
        if (settings.Mode == "xmlSchema" && settings.FailureFormat == "soapFault")
        {
            var detail = "<errors>" + string.Concat(errors.Select(e => $"<error>{XmlTools.EscapeText(e)}</error>")) + "</errors>";
            var version = context.RequestSoap?.Version ?? SoapTools.VersionFromContentType(context.Request.ContentType);
            SoapXmlProcessor.WriteFault(context, version, server: false, "Invalid request", detail, status);
            context.Stop($"Validation failed: {string.Join("; ", errors.Take(3))}{(errors.Count > 3 ? "; …" : "")}");
            return Task.CompletedTask;
        }

        context.Response.StatusCode = status;
        var body = string.IsNullOrWhiteSpace(settings.FailureBody)
            ? ScribanRenderer.ToJson(new ScriptObject { ["error"] = "Invalid request", ["details"] = validation["errors"] })
            : renderer.Render(settings.FailureBody, context, new Dictionary<string, object?> { ["validation"] = validation });
        context.Response.SetBody(body);
        context.Response.ContentType = body.AsSpan().TrimStart().StartsWith("<") ? "application/xml; charset=utf-8" : "application/json; charset=utf-8";
        context.Stop($"Validation failed: {string.Join("; ", errors.Take(3))}{(errors.Count > 3 ? "; …" : "")}");
        return Task.CompletedTask;
    }

    private static void ValidateBody(ProcessorContext context, JsonSchema schema, List<string> errors)
    {
        JsonNode? body;
        try
        {
            body = string.IsNullOrWhiteSpace(context.Request.Body) ? null : JsonNode.Parse(context.Request.Body);
        }
        catch (JsonException ex)
        {
            errors.Add($"Body is not valid JSON: {ex.Message}");
            return;
        }

        using var document = JsonDocument.Parse(body?.ToJsonString() ?? "null");
        var result = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (result.IsValid)
        {
            return;
        }

        foreach (var detail in result.Details ?? [])
        {
            if (detail.Errors is null)
            {
                continue;
            }

            foreach (var (keyword, message) in detail.Errors)
            {
                // These only say "a child failed"; the child's own error is listed too.
                if (keyword is "properties" or "items" or "prefixItems" or "allOf" or "$ref" or "patternProperties" or "additionalItems")
                {
                    continue;
                }

                var location = detail.InstanceLocation.ToString();
                errors.Add($"{(location.Length == 0 ? "body" : "body" + location)}: {message}");
            }
        }

        if (errors.Count == 0)
        {
            errors.Add("Body does not match the schema.");
        }
    }

    private static void ValidateXml(ProcessorContext context, string? schemaText, List<string> errors)
    {
        XDocument document;
        try
        {
            document = XmlTools.Parse(context.Request.Body);
        }
        catch (XmlException ex)
        {
            errors.Add($"Body is not valid XML: {ex.Message}");
            return;
        }

        if (string.IsNullOrWhiteSpace(schemaText))
        {
            return;
        }

        var schemas = GetXmlSchema(schemaText);
        // A SOAP envelope is checked by what's inside its Body; the envelope itself isn't in the schema.
        var targets = context.RequestSoap is not null
            ? document.Root!.Elements().Where(e => e.Name.LocalName == "Body").SelectMany(b => b.Elements()).ToList()
            : [document.Root!];
        foreach (var target in targets)
        {
            var copy = new XDocument(new XElement(target));
            copy.Validate(schemas, (_, e) =>
            {
                if (errors.Count < 50)
                {
                    errors.Add($"{target.Name.LocalName}: {e.Message}");
                }
            });
        }
    }

    private static XmlSchemaSet GetXmlSchema(string text) => XmlSchemas.GetOrAdd(text, t =>
    {
        try
        {
            var set = new XmlSchemaSet { XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(t), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            set.Add(XmlSchema.Read(reader, null) ?? throw new XmlSchemaException("The schema is empty."));
            set.Compile();
            return set;
        }
        catch (Exception ex) when (ex is XmlException or XmlSchemaException)
        {
            throw new ProcessorException($"The XML schema is not valid: {ex.Message}");
        }
    });

    /// <summary>Reads an XSD the way a request is checked against it; returns what's wrong, or null.</summary>
    public static string? CheckXmlSchema(string schema)
    {
        try
        {
            GetXmlSchema(schema);
            return null;
        }
        catch (ProcessorException ex)
        {
            return ex.Message;
        }
    }

    private static JsonSchema GetSchema(string text) => Schemas.GetOrAdd(text, t =>
    {
        try
        {
            return JsonSchema.FromText(t);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new ProcessorException($"The schema is not valid: {ex.Message}");
        }
    });

    /// <summary>Parses a JSON or YAML document; used when saving too, to report a broken schema early.</summary>
    public static string? CheckSettings(string mode, string? schema, string? openApi)
    {
        try
        {
            if (mode == "jsonSchema" && !string.IsNullOrWhiteSpace(schema))
            {
                GetSchema(schema);
            }
            else if (mode == "openApi" && !string.IsNullOrWhiteSpace(openApi))
            {
                GetOpenApi(openApi);
            }

            return null;
        }
        catch (ProcessorException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Reads a JSON schema the way a request is checked against it; returns what's wrong, or null.</summary>
    public static string? CheckSchema(string schema)
    {
        try
        {
            return CheckSettings("jsonSchema", schema, null);
        }
        catch (Exception ex)
        {
            return $"The schema is not valid: {ex.Message}";
        }
    }

    /// <summary>Reads an OpenAPI description the way a request is checked against it; returns what's wrong, or null.</summary>
    public static string? CheckOpenApi(string openApi) => CheckSettings("openApi", null, openApi);

    private static OpenApiContract GetOpenApi(string text)
    {
        try
        {
            return OpenApiContract.Parse(text);
        }
        catch (OpenApiSpecException ex)
        {
            throw new ProcessorException(ex.Message);
        }
    }

    private static void ValidateOpenApi(ProcessorContext context, string text, List<string> errors)
    {
        var contract = GetOpenApi(text);
        var request = context.Request;
        if (contract.Find(request.Method, request.Path, null, out var problem) is not { } found)
        {
            errors.Add(problem);
            return;
        }

        // Required query and header parameters (path parameters are already satisfied by the match).
        var parameters = (found.PathItem["parameters"] as JsonArray ?? []).Concat(found.Operation["parameters"] as JsonArray ?? []);
        foreach (var parameter in parameters.Select(contract.Resolve).OfType<JsonObject>())
        {
            var name = OpenApiContract.Text(parameter["name"]) ?? string.Empty;
            var place = OpenApiContract.Text(parameter["in"]);
            var missing = OpenApiContract.IsTrue(parameter["required"]) && place switch
            {
                "query" => !request.Query.ContainsKey(name),
                "header" => !request.Headers.ContainsKey(name.ToLowerInvariant()),
                _ => false,
            };
            if (missing)
            {
                errors.Add($"Missing {place} parameter {name}");
            }
        }

        if (contract.Resolve(found.Operation["requestBody"]) is not JsonObject requestBody)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Body))
        {
            if (OpenApiContract.IsTrue(requestBody["required"]))
            {
                errors.Add("A request body is required.");
            }

            return;
        }

        var media = (requestBody["content"] as JsonObject)?.FirstOrDefault(kv => kv.Key.Contains("json", StringComparison.OrdinalIgnoreCase)).Value;
        if ((contract.Resolve(media) as JsonObject)?["schema"] is not { } schema)
        {
            return;
        }

        try
        {
            errors.AddRange(contract.Schema(schema, forResponse: false).Check(request.Body, "body", formats: false));
        }
        catch (OpenApiSpecException ex)
        {
            throw new ProcessorException(ex.Message);
        }
    }
}
