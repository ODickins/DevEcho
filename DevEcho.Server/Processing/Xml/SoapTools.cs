using System.Xml;
using System.Xml.Linq;
using DevEcho.Server.Requests;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Xml;

/// <summary>What a SOAP request says: version, action, operation and its namespace, with Header and the operation as objects.</summary>
public sealed record SoapRequest(string Version, string? Action, string? Operation, string? Namespace, XElement? Header, XElement? OperationElement)
{
    /// <summary>request.soap in templates.</summary>
    public ScriptObject ToScriptObject() => new()
    {
        ["version"] = Version,
        ["action"] = Action,
        ["operation"] = Operation,
        ["namespace"] = Namespace,
        ["header"] = Header is null ? null : XmlTools.ToValue(Header),
        ["body"] = OperationElement is null ? null : XmlTools.ToValue(OperationElement),
    };
}

public static class SoapTools
{
    /// <summary>SOAP 1.2 when the content type is application/soap+xml, otherwise 1.1.</summary>
    public static string VersionFromContentType(string? contentType) =>
        contentType?.Contains("application/soap+xml", StringComparison.OrdinalIgnoreCase) == true ? "1.2" : "1.1";

    /// <summary>The SOAPAction header (1.1) or the action= content type parameter (1.2).</summary>
    public static string? Action(RequestData request)
    {
        var header = request.Headers.GetValueOrDefault("soapaction")?.Trim('"', ' ');
        if (!string.IsNullOrEmpty(header))
        {
            return header;
        }

        var part = request.ContentType?.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("action=", StringComparison.OrdinalIgnoreCase));
        return part?["action=".Length..].Trim('"');
    }

    /// <summary>Reads a SOAP envelope; null when the document isn't one.</summary>
    public static SoapRequest? Read(XDocument? document, RequestData request)
    {
        var envelope = document?.Root;
        if (envelope is null || envelope.Name.LocalName != "Envelope"
            || envelope.Name.NamespaceName is not (Soap11 or Soap12))
        {
            return null;
        }

        var version = envelope.Name.NamespaceName == Soap12 ? "1.2" : "1.1";
        var header = envelope.Elements().FirstOrDefault(e => e.Name.LocalName == "Header");
        var body = envelope.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
        var operation = body?.Elements().FirstOrDefault();
        return new SoapRequest(version, Action(request), operation?.Name.LocalName, NullIfEmpty(operation?.Name.NamespaceName), header, operation);
    }

    private const string Soap11 = XmlTools.Soap11;
    private const string Soap12 = XmlTools.Soap12;

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    /// <summary>"1.2" stays 1.2; anything else is 1.1.</summary>
    public static string NormalizeVersion(string? version) => version?.Trim() is "1.2" or "12" ? "1.2" : "1.1";

    /// <summary>The content type SOAP answers carry: text/xml for 1.1, application/soap+xml for 1.2.</summary>
    public static string ContentType(string? version) =>
        NormalizeVersion(version) == "1.2" ? "application/soap+xml; charset=utf-8" : "text/xml; charset=utf-8";

    /// <summary>Wraps XML in a SOAP Envelope and Body (and a Header when given).</summary>
    public static string Envelope(string? body, string? version, string? header = null)
    {
        var v = NormalizeVersion(version);
        var (prefix, ns) = v == "1.2" ? ("env", Soap12) : ("soap", Soap11);
        var headerXml = string.IsNullOrWhiteSpace(header) ? string.Empty : $"\n  <{prefix}:Header>\n{Indent(header.Trim(), "    ")}\n  </{prefix}:Header>";
        var bodyXml = string.IsNullOrWhiteSpace(body) ? string.Empty : $"\n{Indent(body.Trim(), "    ")}\n  ";
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <{prefix}:Envelope xmlns:{prefix}="{ns}">{headerXml}
              <{prefix}:Body>{bodyXml}</{prefix}:Body>
            </{prefix}:Envelope>
            """;
    }

    /// <summary>A SOAP fault envelope. code is client/sender or server/receiver; detail that parses as XML goes in as XML.</summary>
    public static string Fault(string? message, string? code, string? detail, string? version)
    {
        var server = code?.Trim().ToLowerInvariant() is "server" or "receiver";
        var text = XmlTools.Escape(message ?? string.Empty);
        var detailXml = string.IsNullOrWhiteSpace(detail) ? null : AsXml(detail);
        if (NormalizeVersion(version) == "1.2")
        {
            return $"""
                <?xml version="1.0" encoding="utf-8"?>
                <env:Envelope xmlns:env="{Soap12}">
                  <env:Body>
                    <env:Fault>
                      <env:Code><env:Value>env:{(server ? "Receiver" : "Sender")}</env:Value></env:Code>
                      <env:Reason><env:Text xml:lang="en">{text}</env:Text></env:Reason>{(detailXml is null ? "" : $"\n          <env:Detail>{detailXml}</env:Detail>")}
                    </env:Fault>
                  </env:Body>
                </env:Envelope>
                """;
        }

        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <soap:Envelope xmlns:soap="{Soap11}">
              <soap:Body>
                <soap:Fault>
                  <faultcode>soap:{(server ? "Server" : "Client")}</faultcode>
                  <faultstring>{text}</faultstring>{(detailXml is null ? "" : $"\n          <detail>{detailXml}</detail>")}
                </soap:Fault>
              </soap:Body>
            </soap:Envelope>
            """;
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
            return XmlTools.Escape(detail);
        }
    }

    private static string Indent(string text, string by) =>
        string.Join('\n', text.Split('\n').Select(line => line.Length == 0 ? line : by + line.TrimEnd('\r')));
}
