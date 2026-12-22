using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Scriban;
using Scriban.Runtime;

namespace DevEcho.Server.Processing;

/// <param name="Type">text, number, boolean, list or value: what the editor writes as a placeholder.</param>
public sealed record TemplateParameter(string Name, string Type, bool Required, string? Description);

/// <param name="Name">As written in a template, e.g. string.upcase.</param>
/// <param name="Group">Where the function picker lists it, e.g. Text.</param>
/// <param name="Piped">Reads best as value | function, so the picker writes it that way.</param>
/// <param name="Example">A whole template, braces and all.</param>
/// <param name="Output">What the example gives, when it's the same every time.</param>
public sealed record TemplateFunction(
    string Name,
    string Group,
    string Summary,
    IReadOnlyList<TemplateParameter> Parameters,
    bool Piped,
    string? Example,
    string? Output);

/// <summary>
/// Every function templates can call, for the editor's function picker and suggestions. Ours are described here;
/// Scriban's come from the library itself and its XML docs, so an upgrade brings new ones along.
/// Also home to our small text helpers.
/// </summary>
public static partial class TemplateFunctions
{
    private static readonly (string Key, string Group)[] ScribanGroups =
    [
        ("string", "Text"), ("array", "Lists"), ("date", "Dates"), ("math", "Numbers"), ("object", "Objects"),
        ("regex", "Regular expressions"), ("timespan", "Time spans"), ("html", "HTML"),
    ];

    /// <summary>Functions whose first argument isn't a value to work on.</summary>
    private static readonly HashSet<string> NotPiped = new(StringComparer.Ordinal) { "math.random" };

    /// <summary>Scriban's docs for these are a full reference page, too long for a picker.</summary>
    private static readonly Dictionary<string, (string Summary, string Example, string? Output)> Shorter = new(StringComparer.Ordinal)
    {
        ["date.to_string"] = ("Writes a date in a format, such as %F for 2026-01-31, %T for 14:05:09 or %d %b %Y for 31 Jan 2026.",
            "{{ date.now | date.to_string \"%FT%TZ\" }}", null),
        ["date.parse"] = ("Reads text as a date.", "{{ date.parse \"2026-01-31\" | date.add_days 1 | date.to_string \"%F\" }}", "2026-02-01"),
        ["html.url_escape"] = ("Escapes the characters a URL can't hold, leaving ones with a meaning such as / and ? as they are.",
            "{{ \"/a b?c=d\" | html.url_escape }}", "/a%20b?c=d"),
    };

    private static readonly IReadOnlyList<TemplateFunction> Ours =
    [
        new("remove_whitespace", "Common", "Takes out every space, tab and line break. Anything that isn't text is left as it is.",
            [Param("value")], true, "{{ \"07700 900 123\" | remove_whitespace }}", "07700900123"),
        new("trim", "Common", "Takes spaces, tabs and line breaks off both ends. Anything that isn't text is left as it is.",
            [Param("value")], true, "{{ \"  hello world  \" | trim }}", "hello world"),
        new("to_json", "Common", "Writes a value as JSON: text gets quotes and escapes, lists and objects come out whole. Put it last, after any other functions.",
            [Param("value")], true, "{{ request.json.name | to_json }}", null),
        new("parse_json", "Common", "Reads JSON text into an object, or null when it isn't JSON.",
            [Param("text", "text")], true, "{{ (parse_json '{\"id\": 42}').id }}", "42"),
        new("guid", "Common", "Makes a new random GUID.", [], false, "{{ guid }}", null),
        new("fake.between", "Fake data", "A random whole number between two numbers, both included.",
            [Param("min", "number"), Param("max", "number")], false, "{{ fake.between 1 10 }}", null),
        new("fake.pick", "Fake data", "Picks one item from a list at random.",
            [Param("items", "list")], false, "{{ fake.pick [\"red\", \"green\", \"blue\"] }}", null),
        new("store.set", "Store", "Writes one field of a Stateful store record.",
            [Param("name", "text"), Param("key", "text"), Param("field", "text"), Param("value")], false,
            "{{ store.set \"orders\" request.route.id \"status\" \"paid\" }}", null),
        new("hmac.sha256", "Signing", "Signs text with a key (HMAC SHA-256), as lower-case hex.",
            [Param("data", "text"), Param("key", "text")], true, "{{ request.body | hmac.sha256 \"secret\" }}", null),
        new("hmac.sha1", "Signing", "Signs text with a key (HMAC SHA-1), as lower-case hex.",
            [Param("data", "text"), Param("key", "text")], true, "{{ request.body | hmac.sha1 \"secret\" }}", null),
        new("to_xml", "XML", "Writes an object as XML. Keys starting with @ become attributes and #text the element's text.",
            [Param("value"), Param("root", "text", false, "Name of the root element"), Param("indent", "boolean", false)], true, "{{ vars.order | to_xml \"Order\" }}", null),
        new("parse_xml", "XML", "Reads XML text into an object with namespaces dropped, or null when it isn't XML.",
            [Param("text", "text")], true, "{{ (parse_xml \"<Order><Id>42</Id></Order>\").Order.Id }}", "42"),
        new("xml.escape", "XML", "Escapes &, <, > and quotes, so text is safe inside an element or attribute.",
            [Param("value")], true, "{{ \"Fish & chips\" | xml.escape }}", "Fish &amp; chips"),
        new("xml.cdata", "XML", "Wraps text in a CDATA section.", [Param("value")], true, "{{ \"a < b\" | xml.cdata }}", "<![CDATA[a < b]]>"),
        new("xml.parse", "XML", "The same as parse_xml.", [Param("text", "text")], true, "{{ (xml.parse previous.body).Order.Id }}", null),
        new("xml.to_xml", "XML", "The same as to_xml.",
            [Param("value"), Param("root", "text", false, "Name of the root element"), Param("indent", "boolean", false)], true, "{{ vars.order | xml.to_xml \"Order\" }}", null),
        new("xml.xpath", "XML", "Runs XPath over XML text, with namespaces ignored.",
            [Param("source", "text"), Param("xpath", "text")], true, "{{ request.body | xml.xpath \"//Order/Id\" }}", null),
        new("xml.pretty", "XML", "Indents XML text again.", [Param("text", "text")], true, "{{ previous.body | xml.pretty }}", null),
        new("xml.list", "XML", "Always gives a list, for elements that may appear once or many times.",
            [Param("value")], true, "{{ for line in (request.xml.Order.Line | xml.list) }}{{ line.Sku }} {{ end }}", null),
        new("xml.text", "XML", "An element's own text, also when it has attributes.", [Param("value")], true, "{{ request.xml.Order.Total | xml.text }}", null),
        new("soap.envelope", "SOAP", "Wraps XML in an Envelope and Body, in the request's SOAP version unless you give one.",
            [Param("body", "text"), Param("version", "text", false, "1.1 or 1.2"), Param("header", "text", false)], true, "{{ soap.envelope \"<Pong/>\" }}", null),
        new("soap.fault", "SOAP", "A whole fault envelope.",
            [Param("message", "text"), Param("code", "text", false, "client (the default) or server"), Param("detail", "text", false), Param("version", "text", false, "1.1 or 1.2")],
            false, "{{ soap.fault \"Order not found\" \"client\" }}", null),
        new("soap.content_type", "SOAP", "text/xml for SOAP 1.1, application/soap+xml for 1.2.",
            [Param("version", "text", false, "1.1 or 1.2")], false, "{{ soap.content_type }}", null),
    ];

    private static readonly Lazy<IReadOnlyList<TemplateFunction>> All = new(() => [.. Ours, .. FromScriban()]);

    public static IReadOnlyList<TemplateFunction> Catalogue => All.Value;

    /// <summary>Adds remove_whitespace and trim beside to_json.</summary>
    public static void AddTextHelpers(ScriptObject globals)
    {
        globals.Import("remove_whitespace", new Func<object?, object?>(RemoveWhitespace));
        globals.Import("trim", new Func<object?, object?>(Trim));
    }

    /// <summary>Text without any whitespace. Other values pass through, so a number stays a number for to_json.</summary>
    public static object? RemoveWhitespace(object? value) =>
        OnText(value, text => string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    /// <summary>Text without whitespace at either end. Other values pass through.</summary>
    public static object? Trim(object? value) => OnText(value, text => text.Trim());

    /// <summary>
    /// "to_json name | trim" runs to_json first, so the text arrives as a quoted JSON string. Work on what's inside the
    /// quotes and write it back, or the spaces next to them (and escaped line breaks) would be missed.
    /// </summary>
    private static object? OnText(object? value, Func<string, string> change)
    {
        if (value is not string text)
        {
            return value;
        }

        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            try
            {
                if (JsonSerializer.Deserialize<string>(text) is { } inner)
                {
                    return ScribanRenderer.ToJson(change(inner));
                }
            }
            catch (JsonException)
            {
                // Quotes that aren't a JSON string: treat it as plain text.
            }
        }

        return change(text);
    }

    private static TemplateParameter Param(string name, string type = "value", bool required = true, string? description = null) =>
        new(name, type, required, description);

    private static List<TemplateFunction> FromScriban()
    {
        var builtins = TemplateContext.GetDefaultBuiltinObject();
        var docs = LoadDocs();
        var functions = new List<TemplateFunction>();
        foreach (var (key, group) in ScribanGroups)
        {
            if (builtins[key] is not ScriptObject members)
            {
                continue;
            }

            foreach (var name in members.Keys.Order(StringComparer.Ordinal))
            {
                if (members[name] is not IScriptFunctionInfo function)
                {
                    continue;
                }

                var fullName = $"{key}.{name}";
                docs.TryGetValue($"{members.GetType().Name}.{name}", out var doc);
                var parameters = Enumerable.Range(0, function.ParameterCount)
                    .Select(function.GetParameterInfo)
                    .Select((p, i) => new TemplateParameter(p.Name, TypeName(p.ParameterType), i < function.RequiredParameterCount, Doc(doc, "param", p.Name)))
                    .ToList();
                var summary = Doc(doc, "summary") ?? string.Empty;
                var (example, output) = Example(doc);
                if (Shorter.TryGetValue(fullName, out var shorter))
                {
                    (summary, example, output) = shorter;
                }

                functions.Add(new TemplateFunction(fullName, group, summary, parameters,
                    parameters.Count > 0 && !NotPiped.Contains(fullName), example, output));
            }
        }

        return functions;
    }

    private static string TypeName(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) ? "text"
            : type == typeof(bool) ? "boolean"
            : type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(float) || type == typeof(decimal) ? "number"
            : type != typeof(object) && typeof(IEnumerable).IsAssignableFrom(type) ? "list"
            : "value";
    }

    /// <summary>Scriban's XML docs by "StringFunctions.upcase".</summary>
    private static Dictionary<string, XElement> LoadDocs()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Scriban.xml");
        var docs = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (stream is null)
        {
            return docs;
        }

        foreach (var member in XDocument.Load(stream).Descendants("member"))
        {
            var match = FunctionMember().Match(member.Attribute("name")?.Value ?? string.Empty);
            if (match.Success)
            {
                // Overloads share a name, and Scriban writes the example on only one of them.
                var name = $"{match.Groups[1].Value}.{StandardMemberRenamer.Rename(match.Groups[2].Value)}";
                if (!docs.TryGetValue(name, out var known) || (Example(known).Example is null && Example(member).Example is not null))
                {
                    docs[name] = member;
                }
            }
        }

        return docs;
    }

    private static string? Doc(XElement? member, string element, string? name = null)
    {
        var text = member?.Elements(element).FirstOrDefault(e => name is null || e.Attribute("name")?.Value == name)?.Value;
        return string.IsNullOrWhiteSpace(text) ? null : Spaces().Replace(text, " ").Trim().Replace("`", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The remarks hold a template block and then its output.</summary>
    private static (string? Example, string? Output) Example(XElement? member)
    {
        var blocks = CodeBlock().Matches(member?.Element("remarks")?.Value ?? string.Empty)
            .Select(m => string.Join('\n', m.Groups[1].Value.Split('\n').Select(l => l.Trim())).Trim())
            .ToList();
        return (blocks.ElementAtOrDefault(0), blocks.ElementAtOrDefault(1));
    }

    [GeneratedRegex(@"^M:Scriban\.Functions\.(\w+)\.(\w+)(?:\(|$)")]
    private static partial Regex FunctionMember();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"```[\w-]*\s*\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex CodeBlock();
}
