using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using DevEcho.Server.Processing.Xml;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class XPathValueSetting
{
    public string Name { get; set; } = string.Empty;
    public string XPath { get; set; } = string.Empty;
}

public sealed class SoapXmlSettings
{
    public List<XPathValueSetting> Values { get; set; } = [];
    public bool IgnoreNamespaces { get; set; } = true;
    public string SaveAs { get; set; } = "soap";
    public string OnProblem { get; set; } = "fault";
    public bool RequireAll { get; set; }
    public bool AlwaysFault { get; set; }
    public string FaultCode { get; set; } = "client";
    public string FaultString { get; set; } = "Something went wrong";
    public string? FaultDetail { get; set; }
    public int FaultStatus { get; set; } = 500;
}

/// <summary>Reads a SOAP or XML request into vars with XPath, and answers proper SOAP faults (1.1 or 1.2, matching the request).</summary>
public sealed class SoapXmlProcessor(ScribanRenderer renderer) : Processor<SoapXmlSettings>
{
    public const string TypeName = "soap-xml";
    public const string Soap11 = XmlTools.Soap11;
    public const string Soap12 = XmlTools.Soap12;

    public override string Type => TypeName;
    public override string Name => "SOAP / XML";
    public override string Category => ProcessorCategories.Protocols;
    public override string Description => "Reads values from a SOAP or XML request with XPath into vars, and answers SOAP faults when you ask or when the XML is wrong.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("values", "Values", ProcessorFieldKinds.Rows,
            new JsonArray(new JsonObject { ["name"] = "id", ["xpath"] = "//Body/*[1]/id" }),
            "Saved as vars.<save as>.values.<name>. One match gives its text, several give a list, and functions such as count(//item) give their result.",
            Columns: [Field.Text("name", "Name", ""), Field.Text("xpath", "XPath", "")]),
        Field.Switch("ignoreNamespaces", "Ignore namespaces", true, "On: write //Body/GetOrder/id instead of //soap:Body/ns:GetOrder/ns:id."),
        Field.SaveAs("soap", "Later steps read vars.<name>.values, .operation (first element in the Body), .namespace, .action (SOAPAction), .version (1.1 or 1.2), .body (the operation as an object), .header and .body_xml. Templates can also read request.soap directly."),
        Field.Select("onProblem", "When the XML is broken", ["fault=Answer with a SOAP fault", "continue=Carry on, save the problem in .error"]),
        Field.Switch("requireAll", "Fault when a value is missing", false, visibleWhen: "onProblem=fault"),
        Field.Switch("alwaysFault", "Always answer with a fault", false, "On: this step answers with the fault below and the branch stops. Use it in a branch with conditions."),
        Field.Select("faultCode", "Fault code", ["client=Client / Sender (the caller's fault)", "server=Server / Receiver (our fault)"]),
        Field.ScribanLine("faultString", "Fault message", "Something went wrong", "Scriban. Used for faults you ask for; broken XML says what's wrong instead."),
        Field.Template("faultDetail", "Fault detail", "", "Optional Scriban. XML goes in as XML, anything else as text.", "alwaysFault=true"),
        Field.Number("faultStatus", "Fault status", 500, 400, 599, "SOAP 1.1 and 1.2 both expect 500 for faults."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SoapXmlSettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var version = SoapTools.VersionFromContentType(request.ContentType);
        var values = new ScriptObject();
        var saved = new ScriptObject
        {
            ["version"] = version, ["action"] = SoapTools.Action(request), ["values"] = values, ["operation"] = null, ["namespace"] = null,
            ["header"] = null, ["body"] = null, ["body_xml"] = null, ["error"] = null,
        };
        ProcessorResults.Save(context, settings.SaveAs, saved);

        XDocument document;
        try
        {
            document = XmlTools.Parse(request.Body);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return Problem(context, settings, saved, version, $"The request isn't valid XML: {ex.Message}");
        }

        var soap = SoapTools.Read(document, request);
        if (soap is not null)
        {
            version = soap.Version;
            saved["operation"] = soap.Operation;
            saved["namespace"] = soap.Namespace;
            saved["header"] = soap.Header is null ? null : XmlTools.ToValue(soap.Header);
            saved["body"] = soap.OperationElement is null ? null : XmlTools.ToValue(soap.OperationElement);
        }

        saved["version"] = version;
        var body = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
        saved["body_xml"] = body is null ? null : string.Concat(body.Nodes().Select(n => n.ToString()));
        var operation = soap?.Operation;

        var searched = settings.IgnoreNamespaces ? XmlTools.WithoutNamespaces(document) : document;
        var missing = new List<string>();
        foreach (var row in settings.Values.Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.XPath)))
        {
            object? value;
            try
            {
                value = XmlTools.XPath(searched, row.XPath.Trim(), ignoreNamespaces: false);
            }
            catch (XPathException ex)
            {
                throw new ProcessorException($"XPath for {row.Name.Trim()} doesn't work: {ex.Message}");
            }

            values[row.Name.Trim()] = value;
            if (value is null)
            {
                missing.Add(row.Name.Trim());
            }
        }

        if (settings.AlwaysFault)
        {
            var detail = string.IsNullOrWhiteSpace(settings.FaultDetail) ? null : renderer.Render(settings.FaultDetail, context);
            WriteFault(context, version, settings.FaultCode == "server", renderer.Render(settings.FaultString, context), detail, settings.FaultStatus);
            context.Stop($"Answered a SOAP {version} fault");
            return Task.CompletedTask;
        }

        if (settings.RequireAll && missing.Count > 0 && settings.OnProblem == "fault")
        {
            return Problem(context, settings, saved, version, $"Missing {string.Join(", ", missing)} in the request.");
        }

        context.StepNote = $"SOAP {version} {operation ?? "(no operation)"}; read {values.Count - missing.Count} of {values.Count} value(s)";
        return Task.CompletedTask;
    }

    private Task Problem(ProcessorContext context, SoapXmlSettings settings, ScriptObject saved, string version, string message)
    {
        saved["error"] = message;
        if (settings.OnProblem == "continue")
        {
            context.StepNote = message;
            return Task.CompletedTask;
        }

        WriteFault(context, version, server: false, message, null, settings.FaultStatus);
        context.Stop(message);
        return Task.CompletedTask;
    }

    /// <summary>Writes a SOAP fault envelope in the request's SOAP version.</summary>
    public static void WriteFault(ProcessorContext context, string version, bool server, string message, string? detail, int status)
    {
        context.Response.ContentType = SoapTools.ContentType(version);
        context.Response.StatusCode = status is >= 400 and <= 599 ? status : 500;
        context.Response.SetBody(SoapTools.Fault(message, server ? "server" : "client", detail, version));
    }
}
