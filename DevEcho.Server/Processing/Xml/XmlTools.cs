using System.Collections;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Xml;

/// <summary>
/// XML helpers shared by templates, conditions and processors. XML is read without DTDs or external entities, and
/// turned into plain objects with namespaces dropped: an element with only text is its text, anything else is an
/// object whose attributes are "@name", whose own text is "#text" and whose repeated children are lists.
/// </summary>
public static class XmlTools
{
    public const string Soap11 = "http://schemas.xmlsoap.org/soap/envelope/";
    public const string Soap12 = "http://www.w3.org/2003/05/soap-envelope";

    /// <summary>Bodies bigger than this aren't parsed for templates (the raw text is still there).</summary>
    public const int MaxParsedLength = 10_000_000;

    /// <summary>Parses XML without DTDs or external entities. Throws <see cref="XmlException"/> when it isn't XML.</summary>
    public static XDocument Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new XmlException("The body is empty.");
        }

        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxParsedLength,
        });
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }

    /// <summary>Parses text that looks like XML (starts with "&lt;", or the content type says XML); null otherwise or when broken.</summary>
    public static XDocument? TryParse(string? text, string? contentType = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxParsedLength)
        {
            return null;
        }

        var looksLikeXml = text.AsSpan().TrimStart().StartsWith("<") || IsXmlType(contentType);
        if (!looksLikeXml)
        {
            return null;
        }

        try
        {
            return Parse(text);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The problem with a piece of XML, or null when it is well formed.</summary>
    public static string? Problem(string? text)
    {
        try
        {
            Parse(text ?? string.Empty);
            return null;
        }
        catch (XmlException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>text/xml, application/xml and +xml types such as application/soap+xml.</summary>
    public static bool IsXmlType(string? contentType)
    {
        var type = (contentType ?? string.Empty).Split(';')[0].Trim();
        return type.EndsWith("/xml", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The document as an object: { RootName: ... }.</summary>
    public static ScriptObject? ToObject(XDocument? document)
    {
        if (document?.Root is not { } root)
        {
            return null;
        }

        return new ScriptObject { [root.Name.LocalName] = ToValue(root) };
    }

    /// <summary>One element as a value: its text when it has only text, otherwise an object.</summary>
    public static object? ToValue(XElement element)
    {
        var attributes = element.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList();
        var children = element.Elements().ToList();
        if (attributes.Count == 0 && children.Count == 0)
        {
            return element.Value;
        }

        var result = new ScriptObject();
        foreach (var attribute in attributes)
        {
            result["@" + attribute.Name.LocalName] = attribute.Value;
        }

        foreach (var group in children.GroupBy(c => c.Name.LocalName))
        {
            var values = group.Select(ToValue).ToList();
            result[group.Key] = values.Count == 1 ? values[0] : new ScriptArray(values);
        }

        var text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        if (text.Length > 0)
        {
            result["#text"] = text;
        }

        return result;
    }

    /// <summary>A copy of the document with every namespace taken off, so XPath can say //Body/GetOrder/id.</summary>
    public static XDocument WithoutNamespaces(XDocument document)
    {
        static XElement Strip(XElement element) => new(
            element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(a.Name.LocalName, a.Value)),
            element.Nodes().Select(n => n is XElement child ? Strip(child) : n));

        return new XDocument(document.Root is null ? null : Strip(document.Root));
    }

    /// <summary>
    /// Runs XPath. One node gives its text, several give a list of texts, none gives null; functions such as
    /// count(//item) or name(/*) give their result. Throws <see cref="XPathException"/> for a broken expression.
    /// </summary>
    public static object? XPath(XDocument document, string xpath, bool ignoreNamespaces = true)
    {
        var searched = ignoreNamespaces ? WithoutNamespaces(document) : document;
        var result = searched.XPathEvaluate(xpath);
        if (result is IEnumerable<object> items)
        {
            var texts = items.Select(i => i switch
            {
                XElement e => e.Value,
                XAttribute a => a.Value,
                XText t => t.Value,
                _ => i.ToString() ?? string.Empty,
            }).ToList();
            return texts.Count switch
            {
                0 => null,
                1 => texts[0],
                _ => new ScriptArray(texts),
            };
        }

        return result is double d && d == Math.Floor(d) && Math.Abs(d) < long.MaxValue ? (long)d : result;
    }

    /// <summary>The XPath result as text for comparing (lists joined with ","), or null when nothing matched.</summary>
    public static string? XPathText(XDocument document, string xpath) => XPath(document, xpath) switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        ScriptArray list => string.Join(",", list.Select(i => Convert.ToString(i, CultureInfo.InvariantCulture))),
        var other => Convert.ToString(other, CultureInfo.InvariantCulture),
    };

    /// <summary>Escapes text for element content or a quoted attribute.</summary>
    public static string Escape(object? value)
    {
        var text = value switch
        {
            null => string.Empty,
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        var builder = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            builder.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }

    /// <summary>Escapes text for element content only (&amp; &lt; &gt;), so messages keep their quotes readable.</summary>
    public static string EscapeText(string? text) =>
        (text ?? string.Empty).Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>Wraps text in CDATA, splitting any "]]&gt;" so the section can't be closed early.</summary>
    public static string CData(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        return "<![CDATA[" + text.Replace("]]>", "]]]]><![CDATA[>", StringComparison.Ordinal) + "]]>";
    }

    /// <summary>Re-indents XML, two spaces per level. Text that isn't XML comes back as it was.</summary>
    public static string Pretty(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text ?? string.Empty;
        }

        try
        {
            var document = Parse(text);
            var settings = new XmlWriterSettings
            {
                Indent = true, IndentChars = "  ", OmitXmlDeclaration = document.Declaration is null, Encoding = new UTF8Encoding(false),
            };
            using var stream = new MemoryStream();
            using (var writer = XmlWriter.Create(stream, settings))
            {
                document.Save(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (XmlException)
        {
            return text;
        }
    }

    /// <summary>
    /// Writes a value as XML, the reverse of <see cref="ToValue"/>: "@name" keys become attributes, "#text" the
    /// element's text, lists repeat the element. With no root name, an object with one key uses that key.
    /// </summary>
    public static string ToXml(object? value, string? root = null, bool indent = true)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            if (value is IDictionary<string, object?> single && single.Count == 1 && !single.Keys.First().StartsWith('@'))
            {
                var only = single.First();
                root = only.Key;
                value = only.Value;
            }
            else
            {
                root = "root";
            }
        }

        var element = Build(root, value, 0);
        return element.ToString(indent ? SaveOptions.None : SaveOptions.DisableFormatting);
    }

    private static XElement Build(string name, object? value, int depth)
    {
        if (depth > 64)
        {
            throw new ArgumentException("The value is nested too deeply to write as XML.");
        }

        var element = new XElement(SafeName(name));
        switch (value)
        {
            case null:
                break;
            case IDictionary<string, object?> fields:
                foreach (var (key, child) in fields)
                {
                    if (key == "#text")
                    {
                        element.Add(new XText(Text(child)));
                    }
                    else if (key.StartsWith('@') && key.Length > 1)
                    {
                        element.SetAttributeValue(SafeName(key[1..]), Text(child));
                    }
                    else if (child is not string && child is IEnumerable list && child is not IDictionary<string, object?>)
                    {
                        foreach (var item in list)
                        {
                            element.Add(Build(key, item, depth + 1));
                        }
                    }
                    else
                    {
                        element.Add(Build(key, child, depth + 1));
                    }
                }

                break;
            case string text:
                element.Value = text;
                break;
            case IEnumerable list:
                foreach (var item in list)
                {
                    element.Add(Build("item", item, depth + 1));
                }

                break;
            default:
                element.Value = Text(value);
                break;
        }

        return element;
    }

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("o", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("o", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static XName SafeName(string name)
    {
        var trimmed = name.Trim();
        return XmlConvert.EncodeLocalName(trimmed.Length == 0 ? "item" : trimmed) ?? "item";
    }

    /// <summary>A list for any value: null is empty, a list stays a list, anything else is a list of one.</summary>
    public static ScriptArray List(object? value) => value switch
    {
        null => [],
        ScriptArray array => array,
        string s => [s],
        IDictionary<string, object?> => [value],
        IEnumerable items => new ScriptArray(items.Cast<object?>()),
        _ => [value],
    };

    /// <summary>An element's own text: the value itself for a text element, "#text" for one with attributes.</summary>
    public static string? TextOf(object? value) => value switch
    {
        null => null,
        string s => s,
        IDictionary<string, object?> fields => fields.TryGetValue("#text", out var text) ? Convert.ToString(text, CultureInfo.InvariantCulture) : string.Empty,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };
}
