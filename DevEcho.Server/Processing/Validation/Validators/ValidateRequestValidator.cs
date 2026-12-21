using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// Required headers are header names; the schema or OpenAPI description for the chosen mode is readable;
/// the step must check something (headers, or a schema / description). Older flows' onFailure "400" / "422" still pass.
/// </summary>
public sealed class ValidateRequestValidator : IProcessorValidator
{
    public string Type => ValidateRequestProcessor.TypeName;

    public IReadOnlyDictionary<string, IReadOnlyList<string>> LegacyOptions { get; } =
        new Dictionary<string, IReadOnlyList<string>> { ["onFailure"] = ["400", "422"] };

    public void Validate(SettingsScope s, StepContext step)
    {
        s.HeaderNameList("requiredHeaders");
        // A step with no headers to require and nothing to check the body against lets every request through.
        var noHeaders = ValueChecks.SplitList(s.Text("requiredHeaders")).Count == 0;
        switch (s.Text("mode"))
        {
            case "openApi":
                if (s.IsEmpty("openApi"))
                {
                    if (noHeaders)
                    {
                        s.Error("openApi", "Paste an OpenAPI description, or list required headers. As it is, this step checks nothing.");
                    }
                }
                else
                {
                    s.OpenApi("openApi");
                }

                break;
            case "xmlSchema":
                // With no XSD the step still checks the body is well-formed XML.
                if (!s.IsEmpty("xmlSchema") && ValidateRequestProcessor.CheckXmlSchema(s.Text("xmlSchema")!) is { } problem)
                {
                    s.Error("xmlSchema", problem);
                }

                break;
            case "headers":
                if (noHeaders)
                {
                    s.Error("requiredHeaders", "List the headers the request must have, e.g. Authorization, Content-Type.");
                }

                break;
            default:
                if (s.IsEmpty("schema"))
                {
                    if (noHeaders)
                    {
                        s.Error("schema", "Paste a JSON schema, or list required headers. As it is, this step checks nothing.");
                    }
                }
                else if (ValueChecks.Json(s.Text("schema")) is { } json)
                {
                    s.Error("schema", json);
                }
                else
                {
                    s.JsonSchema("schema");
                }

                break;
        }
    }
}
