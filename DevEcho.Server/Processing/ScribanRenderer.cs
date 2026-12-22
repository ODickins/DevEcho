using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing.Xml;
using DevEcho.Server.Requests;
using DevEcho.Server.State;
using Scriban;
using Scriban.Runtime;
using Scriban.Syntax;

namespace DevEcho.Server.Processing;

/// <summary>
/// Renders Scriban templates against a <see cref="ProcessorContext"/>.
/// Templates see: request, response (current state), previous (output of the step before),
/// steps (all earlier outputs), flow, branch, vars, plus our own helpers (see <see cref="TemplateFunctions"/>).
/// </summary>
public sealed class ScribanRenderer
{
    private const int MaxCachedTemplates = 1000;
    private static readonly JsonSerializerOptions JsonOutput = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions IndentedJsonOutput = new(JsonOutput) { WriteIndented = true };
    private readonly ConcurrentDictionary<string, Template> _templates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Template> _expressions = new(StringComparer.Ordinal);

    /// <summary>Renders a template. <paramref name="extraGlobals"/> adds names only this template sees (e.g. env, validation).</summary>
    public string Render(string templateText, ProcessorContext context, IReadOnlyDictionary<string, object?>? extraGlobals = null)
    {
        var template = GetTemplate(templateText, _templates, script: false);
        return Run(context, extraGlobals, templateContext => template.Render(templateContext));
    }

    /// <summary>Evaluates a Scriban expression (no braces), e.g. <c>request.json.to | string.starts_with "+44"</c>, and returns its value.</summary>
    public object? Evaluate(string expression, ProcessorContext context)
    {
        var template = GetTemplate(expression, _expressions, script: true);
        return Run(context, null, templateContext => template.Evaluate(templateContext));
    }

    /// <summary>
    /// Renders a template for the template helper: never cached, and every path that read as nothing is reported
    /// with its line, so the helper can say what the sample is missing. With <paramref name="expression"/> the text is
    /// an expression without braces, and the output is its value as JSON.
    /// </summary>
    public TemplateTrace RenderTraced(string templateText, ProcessorContext context, IReadOnlyDictionary<string, object?>? extraGlobals = null, bool expression = false)
    {
        var template = expression
            ? Template.Parse(templateText, lexerOptions: new Scriban.Parsing.LexerOptions { Mode = Scriban.Parsing.ScriptMode.ScriptOnly })
            : Template.Parse(templateText);
        if (template.HasErrors)
        {
            return new TemplateTrace(
                template.Messages.Select(m => new TemplateMessage(m.Message, m.Span.Start.Line + 1, m.Span.Start.Column + 1)).ToList(),
                null, null, []);
        }

        var tracing = new TracingTemplateContext();
        try
        {
            var output = Run(context, extraGlobals, templateContext => expression
                ? ToJsonNode(template.Evaluate(templateContext))?.ToJsonString(IndentedJsonOutput) ?? "null"
                : template.Render(templateContext), tracing);
            return new TemplateTrace([], output, null, tracing.Missing());
        }
        catch (ProcessorException ex)
        {
            return new TemplateTrace([], null, ex.Message, tracing.Missing());
        }
    }

    /// <summary>What templates can read right now, as JSON (functions left out). The template helper shows it as a tree.</summary>
    /// <param name="extraGlobals">Names only the template being written sees, e.g. job in an Async job's bodies.</param>
    public static JsonObject DescribeState(ProcessorContext context, IReadOnlyDictionary<string, object?>? extraGlobals = null)
    {
        var vars = new JsonObject();
        foreach (var (key, value) in context.Variables)
        {
            vars[key] = ToJsonNode(value);
        }

        var store = new JsonObject();
        foreach (var (name, entries) in context.Store.Snapshot(context.Flow.Id).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var byKey = new JsonObject();
            foreach (var (key, data) in entries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Take(50))
            {
                byKey[key] = data.DeepClone();
            }

            store[name] = byKey;
        }

        var state = new JsonObject
        {
            ["request"] = ToJsonNode(BuildRequest(context)),
            ["response"] = ToJsonNode(BuildResponse(context.Response)),
            ["previous"] = context.Previous is { } previous ? ToJsonNode(BuildStep(previous)) : null,
            ["steps"] = new JsonArray(context.Steps.Select(step => ToJsonNode(BuildStep(step))).ToArray()),
            ["flow"] = new JsonObject { ["id"] = context.Flow.Id.ToString(), ["name"] = context.Flow.Name },
            ["branch"] = context.Branch is { } branch ? new JsonObject { ["id"] = branch.Id.ToString(), ["name"] = branch.Name } : null,
            ["vars"] = vars,
            ["store"] = store,
        };
        foreach (var (key, value) in extraGlobals ?? new Dictionary<string, object?>())
        {
            state[key] = ToJsonNode(value);
        }

        return state;
    }

    /// <summary>Scriban's date functions with date.now pinned (Freeze clock).</summary>
    private static ScriptObject FrozenDate(DateTimeOffset now)
    {
        var date = new Scriban.Functions.DateTimeFunctions();
        date.Remove("now");
        date.Import("now", new Func<DateTime>(() => now.UtcDateTime));
        return date;
    }

    private T Run<T>(ProcessorContext context, IReadOnlyDictionary<string, object?>? extraGlobals, Func<TemplateContext, T> run, TemplateContext? templateContext = null)
    {
        var vars = new ScriptObject();
        foreach (var (key, value) in context.Variables)
        {
            vars[key] = value;
        }

        var globals = new ScriptObject
        {
            ["request"] = BuildRequest(context),
            ["response"] = BuildResponse(context.Response),
            ["previous"] = context.Previous is { } previous ? BuildStep(previous) : null,
            ["steps"] = new ScriptArray(context.Steps.Select(BuildStep)),
            ["flow"] = new ScriptObject { ["id"] = context.Flow.Id.ToString(), ["name"] = context.Flow.Name },
            ["branch"] = context.Branch is { } branch ? new ScriptObject { ["id"] = branch.Id.ToString(), ["name"] = branch.Name } : null,
            ["vars"] = vars,
            ["store"] = BuildStore(context),
            ["hmac"] = Hmac,
            ["fake"] = DevEcho.Server.Processing.Processors.FakeData.CreateTemplateObject(),
        };
        globals.Import("guid", new Func<string>(() => Guid.NewGuid().ToString()));
        globals.Import("to_json", new Func<object?, string>(ToJson));
        globals.Import("parse_json", new Func<string?, object?>(ParseJson));
        TemplateFunctions.AddTextHelpers(globals);
        XmlTemplateFunctions.AddGlobals(globals);
        if (context.FrozenNow is { } frozen)
        {
            globals["date"] = FrozenDate(frozen);
        }

        if (extraGlobals is not null)
        {
            foreach (var (key, value) in extraGlobals)
            {
                globals[key] = value;
            }
        }

        templateContext ??= new TemplateContext();
        templateContext.MemberRenamer = member => member.Name;
        templateContext.LoopLimit = 100_000;
        templateContext.RecursiveLimit = 100;
        templateContext.ObjectRecursionLimit = 100;
        // One value converted to text can't grow past this, so "x" | string.pad_left 1000000000 can't eat memory.
        templateContext.LimitToString = MaxStringLength;
        templateContext.EnableNullIndexer = true;
        templateContext.EnableRelaxedMemberAccess = true;
        templateContext.EnableRelaxedTargetAccess = true;
        templateContext.PushGlobal(globals);

        // A runaway template (deep loops over big lists, say) is stopped rather than holding the request forever.
        using var timeout = templateContext.CancellationToken.CanBeCanceled ? null : new CancellationTokenSource(MaxRenderTime);
        if (timeout is not null)
        {
            templateContext.CancellationToken = timeout.Token;
        }

        T result;
        try
        {
            result = run(templateContext);
        }
        catch (ScriptRuntimeException ex) when (timeout is { IsCancellationRequested: true })
        {
            throw new ProcessorException($"Template error: it took longer than {MaxRenderTime.TotalSeconds:0} seconds, so we stopped it ({ex.Message})");
        }
        catch (ScriptRuntimeException ex)
        {
            throw new ProcessorException($"Template error: {ex.Message}");
        }
        catch (OperationCanceledException) when (timeout is { IsCancellationRequested: true })
        {
            throw new ProcessorException($"Template error: it took longer than {MaxRenderTime.TotalSeconds:0} seconds, so we stopped it.");
        }
        finally
        {
            if (timeout is not null)
            {
                templateContext.CancellationToken = default;
            }
        }

        foreach (var (key, value) in vars)
        {
            context.Variables[key] = value;
        }

        return result;
    }

    /// <summary>Longest text one template value may turn into.</summary>
    public const int MaxStringLength = 16 * 1024 * 1024;

    /// <summary>Longest one template may run.</summary>
    public static readonly TimeSpan MaxRenderTime = TimeSpan.FromSeconds(10);

    private static readonly ScriptObject Hmac = CreateHmac();

    private static ScriptObject CreateHmac()
    {
        var hmac = new ScriptObject();
        hmac.Import("sha256", new Func<object?, string, string>((data, key) =>
            Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(AsText(data))))));
        hmac.Import("sha1", new Func<object?, string, string>((data, key) =>
            Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(AsText(data))))));
        return hmac;
    }

    private static string AsText(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        _ => ToJson(value),
    };

    /// <summary>
    /// store.&lt;name&gt;[key].&lt;field&gt; reads Stateful store values; store.set "name" key "field" value writes one.
    /// A store shared with this flow hides a store of the same name shared with all flows.
    /// </summary>
    private static ScriptObject BuildStore(ProcessorContext context)
    {
        var flowId = context.Flow.Id;
        var store = context.Store.Store;
        var root = new StoreRoot();
        foreach (var (name, entries) in context.Store.Snapshot(flowId))
        {
            var byKey = new ScriptObject();
            foreach (var (key, data) in entries)
            {
                byKey[key] = FromJsonNode(data);
            }

            root[name] = byKey;
        }

        root.Import("set", new Action<string, object?, string, object?>((name, key, field, value) =>
        {
            var keyText = AsKey(key);
            var node = ToJsonNode(value);
            context.Store.Update(store.ScopeFor(flowId, name), name, keyText, data => data[field] = node?.DeepClone(), ttl: null);
            if (!root.ContainsKey(name) || root[name] is not ScriptObject byKey)
            {
                root[name] = byKey = new ScriptObject();
            }

            if (byKey[keyText] is not ScriptObject fields)
            {
                byKey[keyText] = fields = new ScriptObject();
            }

            fields[field] = value;
        }));
        return root;
    }

    private static string AsKey(object? key) => key switch
    {
        null => string.Empty,
        string s => s,
        _ => Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    public static object? FromJsonNode(JsonNode? node) => node is null ? null : ParseJson(node.ToJsonString());

    /// <summary>Returns the parse errors for a template, or an empty list when it is valid.</summary>
    public static IReadOnlyList<string> Validate(string templateText)
    {
        var template = Template.Parse(templateText);
        return template.HasErrors ? template.Messages.Select(m => m.ToString()).ToList() : [];
    }

    /// <summary>Returns the parse errors for an expression (as used by Set variables).</summary>
    public static IReadOnlyList<string> ValidateExpression(string expression)
    {
        var template = Template.Parse(expression, lexerOptions: new Scriban.Parsing.LexerOptions { Mode = Scriban.Parsing.ScriptMode.ScriptOnly });
        return template.HasErrors ? template.Messages.Select(m => m.ToString()).ToList() : [];
    }

    private static Template GetTemplate(string text, ConcurrentDictionary<string, Template> cache, bool script)
    {
        if (cache.TryGetValue(text, out var cached))
        {
            return cached;
        }

        var template = script
            ? Template.Parse(text, lexerOptions: new Scriban.Parsing.LexerOptions { Mode = Scriban.Parsing.ScriptMode.ScriptOnly })
            : Template.Parse(text);
        if (template.HasErrors)
        {
            throw new ProcessorException("Template parse error: " + string.Join("; ", template.Messages.Select(m => m.ToString())));
        }

        if (cache.Count >= MaxCachedTemplates)
        {
            cache.Clear();
        }

        cache[text] = template;
        return template;
    }

    private static ScriptObject BuildRequest(ProcessorContext context)
    {
        var request = context.Request;
        var query = new ScriptObject();
        foreach (var (key, values) in request.Query)
        {
            query[key] = values.Length == 1 ? values[0] : new ScriptArray(values);
        }

        var headers = new ScriptObject();
        foreach (var (key, value) in request.Headers)
        {
            headers[key] = value;
        }

        var route = new ScriptObject();
        foreach (var (key, value) in request.Route)
        {
            route[key] = value;
        }

        ScriptObject? form = null;
        if (request.Form is not null)
        {
            form = new ScriptObject();
            foreach (var (key, values) in request.Form)
            {
                form[key] = values.Length == 1 ? values[0] : new ScriptArray(values);
            }
        }

        return new ScriptObject
        {
            ["id"] = request.Id,
            ["timestamp"] = request.Timestamp,
            ["method"] = request.Method,
            ["path"] = request.Path,
            ["query_string"] = request.QueryString,
            ["query"] = query,
            ["headers"] = headers,
            ["route"] = route,
            ["content_type"] = request.ContentType,
            ["body"] = request.Body,
            ["json"] = TryParseJsonBody(request),
            ["xml"] = XmlTools.ToObject(context.RequestXml),
            ["soap"] = context.RequestSoap?.ToScriptObject(),
            ["form"] = form,
            ["remote_ip"] = request.RemoteIp,
        };
    }

    private static ScriptObject BuildResponse(ResponseData response)
    {
        var headers = new ScriptObject();
        foreach (var (key, value) in response.Headers)
        {
            headers[key] = value;
        }

        return new ScriptObject
        {
            ["status_code"] = response.StatusCode,
            ["headers"] = headers,
            ["body"] = response.TextBody,
            ["json"] = ParseJson(response.Body),
            ["xml"] = ParseXmlBody(response.TextBody, response.ContentType),
            ["content_type"] = response.ContentType,
        };
    }

    private static ScriptObject BuildStep(StepOutput step)
    {
        var headers = new ScriptObject();
        foreach (var (key, value) in step.Headers)
        {
            headers[key] = value;
        }

        return new ScriptObject
        {
            ["type"] = step.Type,
            ["name"] = step.Name,
            ["status_code"] = step.StatusCode,
            ["headers"] = headers,
            ["content_type"] = step.ContentType,
            ["body"] = step.Body,
            ["json"] = ParseJson(step.Body),
            ["xml"] = ParseXmlBody(step.Body, step.ContentType),
        };
    }

    /// <summary>A response or step body as an XML object, when it is XML.</summary>
    private static object? ParseXmlBody(string? body, string? contentType) => XmlTools.ToObject(XmlTools.TryParse(body, contentType));

    private static object? TryParseJsonBody(RequestData request)
    {
        var body = request.Body.AsSpan().Trim();
        if (body.IsEmpty)
        {
            return null;
        }

        var looksLikeJson = body[0] is '{' or '['
            || (request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) ?? false);
        return looksLikeJson ? ParseJson(request.Body) : null;
    }

    public static object? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return FromJson(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static object? FromJson(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ToScriptObject(element),
        JsonValueKind.Array => new ScriptArray(element.EnumerateArray().Select(FromJson)),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static ScriptObject ToScriptObject(JsonElement element)
    {
        var obj = new ScriptObject();
        foreach (var property in element.EnumerateObject())
        {
            obj[property.Name] = FromJson(property.Value);
        }

        return obj;
    }

    public static string ToJson(object? value) => ToJsonNode(value)?.ToJsonString(JsonOutput) ?? "null";

    public static JsonNode? ToJsonNode(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.DeepClone();
            case string s:
                return JsonValue.Create(s);
            case bool b:
                return JsonValue.Create(b);
            case int or long or short or byte or sbyte or uint or ulong or ushort:
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            case float or double or decimal:
                return JsonValue.Create(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            case DateTime dt:
                return JsonValue.Create(dt);
            case DateTimeOffset dto:
                return JsonValue.Create(dto);
            case IDictionary<string, object?> dictionary:
            {
                var obj = new JsonObject();
                foreach (var (key, item) in dictionary)
                {
                    obj[key] = ToJsonNode(item);
                }

                return obj;
            }
            case IEnumerable enumerable:
            {
                var array = new JsonArray();
                foreach (var item in enumerable)
                {
                    array.Add(ToJsonNode(item));
                }

                return array;
            }
            default:
                return JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>store.&lt;name&gt; for a store with no values yet is an empty object, so store.x[key].field reads as null.</summary>
    private sealed class StoreRoot : ScriptObject
    {
        public override bool TryGetValue(TemplateContext? context, Scriban.Parsing.SourceSpan span, string member, out object? value)
        {
            if (base.TryGetValue(context, span, member, out value))
            {
                return true;
            }

            value = new ScriptObject();
            return true;
        }
    }
}

/// <summary>A problem in a template, with its 1-based line and column.</summary>
public sealed record TemplateMessage(string Message, int Line, int Column);

/// <summary>A path the template read that had no value (missing, or null) in the sample.</summary>
public sealed record MissingPath(string Path, int Line, int Column);

/// <summary>The result of <see cref="ScribanRenderer.RenderTraced"/>.</summary>
public sealed record TemplateTrace(
    IReadOnlyList<TemplateMessage> ParseErrors,
    string? Output,
    string? RenderError,
    IReadOnlyList<MissingPath> Missing);

/// <summary>Notes every member or index read that came back empty.</summary>
internal sealed class TracingTemplateContext : TemplateContext
{
    private const int MaxMissing = 200;
    private readonly List<MissingPath> _missing = [];

    public override object? Evaluate(ScriptNode? scriptNode, bool aliasReturnedFunction)
    {
        var result = base.Evaluate(scriptNode, aliasReturnedFunction);
        if (result is null && scriptNode is ScriptMemberExpression or ScriptIndexerExpression && _missing.Count < MaxMissing)
        {
            _missing.Add(new MissingPath(scriptNode.ToString().Trim(), scriptNode.Span.Start.Line + 1, scriptNode.Span.Start.Column + 1));
        }

        return result;
    }

    /// <summary>One entry per path and line, leaving out a.b.c when a.b on the same line is already missing.</summary>
    public IReadOnlyList<MissingPath> Missing()
    {
        var distinct = _missing.DistinctBy(m => (m.Path, m.Line)).ToList();
        return distinct
            .Where(m => !distinct.Any(other => other.Line == m.Line && other.Path.Length < m.Path.Length
                && (m.Path.StartsWith(other.Path + ".", StringComparison.Ordinal) || m.Path.StartsWith(other.Path + "[", StringComparison.Ordinal))))
            .OrderBy(m => m.Line).ThenBy(m => m.Column)
            .ToList();
    }
}
