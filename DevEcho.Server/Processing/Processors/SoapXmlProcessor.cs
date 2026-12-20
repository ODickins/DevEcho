using System.Security;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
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
    public const string Soap11 = "http://schemas.xmlsoap.org/soap/envelope/";
    public const string Soap12 = "http://www.w3.org/2003/05/soap-envelope";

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
        Field.SaveAs("soap", "Later steps read vars.<name>.values, .operation (first element in the Body), .action (SOAPAction), .version (1.1 or 1.2) and .body_xml."),
        Field.Select("onProblem", "When the XML is broken", ["fault=Answer with a SOAP fault", "continue=Carry on, save the problem in .error"]),
        Field.Switch("requireAll", "Fault when a value is missing", false, visibleWhen: "onProblem=fault"),
        Field.Switch("alwaysFault", "Always answer with a fault", false, "On: this step answers with the fault below and the branch stops. Use it in a branch with conditions."),
        Field.Select("faultCode", "Fault code", ["client=Client / Sender (the caller's fault)", "server=Server / Receiver (our fault)"]),
        Field.Text("faultString", "Fault message", "Something went wrong", "Scriban. Used for faults you ask for; broken XML says what's wrong instead."),
        Field.Template("faultDetail", "Fault detail", "", "Optional Scriban. XML goes in as XML, anything else as text.", "alwaysFault=true"),
        Field.Number("faultStatus", "Fault status", 500, 400, 599, "SOAP 1.1 and 1.2 both expect 500 for faults."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SoapXmlSettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var version = request.ContentType?.Contains("application/soap+xml", StringComparison.OrdinalIgnoreCase) == true ? "1.2" : "1.1";
        var action = request.Headers.GetValueOrDefault("soapaction")?.Trim('"', ' ')
            ?? ContentTypeAction(request.ContentType);
        var values = new ScriptObject();
        var saved = new ScriptObject { ["version"] = version, ["action"] = action, ["values"] = values, ["operation"] = null, ["body_xml"] = null, ["error"] = null };
        ProcessorResults.Save(context, settings.SaveAs, saved);

        XDocument document;
        try
        {
            document = Parse(request.Body);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return Problem(context, settings, saved, version, $"The request isn't valid XML: {ex.Message}");
        }

        var envelope = document.Root;
        if (envelope?.Name.NamespaceName == Soap12)
        {
            version = "1.2";
        }
        else if (envelope?.Name.NamespaceName == Soap11)
        {
            version = "1.1";
        }

        saved["version"] = version;
        var body = envelope?.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
        var operation = body?.Elements().FirstOrDefault();
        saved["operation"] = operation?.Name.LocalName;
        saved["body_xml"] = body is null ? null : string.Concat(body.Nodes().Select(n => n.ToString()));

        var searched = settings.IgnoreNamespaces ? WithoutNamespaces(document) : document;
        var missing = new List<string>();
        foreach (var row in settings.Values.Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.XPath)))
        {
            object? value;
            try
            {
                value = Read(searched, row.XPath.Trim());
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

        context.StepNote = $"SOAP {version} {operation?.Name.LocalName ?? "(no operation)"}; read {values.Count - missing.Count} of {values.Count} value(s)";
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

    /// <summary>Parses XML without DTDs or external entities.</summary>
    public static XDocument Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new XmlException("The body is empty.");
        }

        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 10_000_000,
        });
        return XDocument.Load(reader);
    }

    private static XDocument WithoutNamespaces(XDocument document)
    {
        static XElement Strip(XElement element) => new(
            element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(a.Name.LocalName, a.Value)),
            element.Nodes().Select(n => n is XElement child ? Strip(child) : n));

        return new XDocument(document.Root is null ? null : Strip(document.Root));
    }

    private static object? Read(XDocument document, string xpath)
    {
        var result = document.XPathEvaluate(xpath);
        if (result is IEnumerable<object> items)
        {
            var texts = items.Select(i => i switch
            {
                XElement e => e.Value,
                XAttribute a => a.Value,
                XText t => t.Value,
                _ => i.ToString(),
            }).ToList();
            return texts.Count switch
            {
                0 => null,
                1 => texts[0],
                _ => new ScriptArray(texts),
            };
        }

        return result;
    }

    private static string? ContentTypeAction(string? contentType)
    {
        var part = contentType?.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("action=", StringComparison.OrdinalIgnoreCase));
        return part?["action=".Length..].Trim('"');
    }

    /// <summary>Writes a SOAP fault envelope in the request's SOAP version.</summary>
    public static void WriteFault(ProcessorContext context, string version, bool server, string message, string? detail, int status)
    {
        var detailXml = detail is null ? null : AsXml(detail);
        string envelope;
        if (version == "1.2")
        {
            envelope = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <env:Envelope xmlns:env="{Soap12}">
                  <env:Body>
                    <env:Fault>
                      <env:Code><env:Value>env:{(server ? "Receiver" : "Sender")}</env:Value></env:Code>
                      <env:Reason><env:Text xml:lang="en">{SecurityElement.Escape(message)}</env:Text></env:Reason>{(detailXml is null ? "" : $"\n          <env:Detail>{detailXml}</env:Detail>")}
                    </env:Fault>
                  </env:Body>
                </env:Envelope>
                """;
            context.Response.ContentType = "application/soap+xml; charset=utf-8";
        }
        else
        {
            envelope = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <soap:Envelope xmlns:soap="{Soap11}">
                  <soap:Body>
                    <soap:Fault>
                      <faultcode>soap:{(server ? "Server" : "Client")}</faultcode>
                      <faultstring>{SecurityElement.Escape(message)}</faultstring>{(detailXml is null ? "" : $"\n          <detail>{detailXml}</detail>")}
                    </soap:Fault>
                  </soap:Body>
                </soap:Envelope>
                """;
            context.Response.ContentType = "text/xml; charset=utf-8";
        }

        context.Response.StatusCode = status is >= 400 and <= 599 ? status : 500;
        context.Response.SetBody(envelope);
    }

    /// <summary>Detail that parses as XML goes in as is; anything else is escaped text.</summary>
    private static string AsXml(string detail)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(detail), new XmlReaderSettings
            {
                ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            });
            while (reader.Read())
            {
            }

            return detail.Trim();
        }
        catch (XmlException)
        {
            return SecurityElement.Escape(detail) ?? string.Empty;
        }
    }
}
