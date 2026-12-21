using System.Reflection;
using System.Xml.XPath;
using Scriban;
using Scriban.Runtime;
using Scriban.Syntax;

namespace DevEcho.Server.Processing.Xml;

/// <summary>
/// The xml and soap objects templates see, plus the top-level to_xml and parse_xml.
/// xml: escape, cdata, parse, to_xml, xpath, pretty, list, text. soap: envelope, fault, content_type.
/// </summary>
public static class XmlTemplateFunctions
{
    /// <summary>xml.* — built once, read-only, shared by every render.</summary>
    public static readonly ScriptObject Xml = CreateXml();

    /// <summary>soap.* — built once; functions read the request's SOAP version from the template's globals.</summary>
    public static readonly ScriptObject Soap = CreateSoap();

    private static ScriptObject CreateXml()
    {
        var xml = new ScriptObject();
        Add(xml, "escape", nameof(Escape));
        Add(xml, "cdata", nameof(CData));
        Add(xml, "parse", nameof(ParseXml));
        Add(xml, "to_xml", nameof(ToXml));
        Add(xml, "xpath", nameof(XPath));
        Add(xml, "pretty", nameof(Pretty));
        Add(xml, "list", nameof(List));
        Add(xml, "text", nameof(Text));
        return xml;
    }

    private static ScriptObject CreateSoap()
    {
        var soap = new ScriptObject();
        Add(soap, "envelope", nameof(Envelope));
        Add(soap, "fault", nameof(Fault));
        Add(soap, "content_type", nameof(ContentType));
        return soap;
    }

    /// <summary>Adds to_xml and parse_xml next to to_json and parse_json.</summary>
    public static void AddGlobals(ScriptObject globals)
    {
        globals["xml"] = Xml;
        globals["soap"] = Soap;
        Add(globals, "to_xml", nameof(ToXml));
        Add(globals, "parse_xml", nameof(ParseXml));
    }

    private static void Add(ScriptObject target, string name, string method)
    {
        var info = typeof(XmlTemplateFunctions).GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"No method {method}.");
        target.SetValue(name, DynamicCustomFunction.Create(null!, info), readOnly: true);
    }

    /// <summary>xml.escape value — escapes &amp; &lt; &gt; " ' so text is safe inside an element or attribute.</summary>
    public static string Escape(object? value) => XmlTools.Escape(value);

    /// <summary>xml.cdata value — wraps text in a CDATA section.</summary>
    public static string CData(object? value) => XmlTools.CData(value);

    /// <summary>xml.parse text — XML text as an object (namespaces dropped), or null when it isn't XML.</summary>
    public static object? ParseXml(string? text) => XmlTools.ToObject(XmlTools.TryParse(text, "application/xml"));

    /// <summary>xml.to_xml value "Root" — writes an object as XML; @name keys are attributes, #text the text.</summary>
    public static string ToXml(object? value, string? root = null, bool indent = true) => XmlTools.ToXml(value, root, indent);

    /// <summary>xml.xpath text "//Body/GetOrder/id" — runs XPath with namespaces ignored.</summary>
    public static object? XPath(object? source, string xpath)
    {
        var text = source switch
        {
            null => null,
            string s => s,
            _ => XmlTools.ToXml(source),
        };
        var document = XmlTools.TryParse(text, "application/xml");
        if (document is null)
        {
            return null;
        }

        try
        {
            return XmlTools.XPath(document, xpath);
        }
        catch (XPathException ex)
        {
            throw new ScriptRuntimeException(default, $"xml.xpath: \"{xpath}\" isn't valid XPath: {ex.Message}");
        }
    }

    /// <summary>xml.pretty text — re-indents XML.</summary>
    public static string Pretty(string? text) => XmlTools.Pretty(text);

    /// <summary>xml.list value — always a list, for elements that may appear once or many times.</summary>
    public static ScriptArray List(object? value) => XmlTools.List(value);

    /// <summary>xml.text value — an element's own text, also when it has attributes.</summary>
    public static string? Text(object? value) => XmlTools.TextOf(value);

    /// <summary>soap.envelope body [version] [header] — wraps XML in an Envelope; version defaults to the request's (or 1.1).</summary>
    public static string Envelope(TemplateContext context, string? body, string? version = null, string? header = null) =>
        SoapTools.Envelope(body, version ?? RequestVersion(context), header);

    /// <summary>soap.fault message [code] [detail] [version] — a whole fault envelope. code: client (default) or server.</summary>
    public static string Fault(TemplateContext context, string? message, string? code = null, string? detail = null, string? version = null) =>
        SoapTools.Fault(message, code, detail, version ?? RequestVersion(context));

    /// <summary>soap.content_type [version] — text/xml for 1.1, application/soap+xml for 1.2.</summary>
    public static string ContentType(TemplateContext context, string? version = null) =>
        SoapTools.ContentType(version ?? RequestVersion(context));

    private static string? RequestVersion(TemplateContext context)
    {
        var request = context.GetValue(new ScriptVariableGlobal("request")) as ScriptObject;
        return (request?["soap"] as ScriptObject)?["version"] as string
            ?? (request?["content_type"] as string is { } type ? SoapTools.VersionFromContentType(type) : null);
    }
}
