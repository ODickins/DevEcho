using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Echo;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class WebSocketRuleSetting
{
    public string Match { get; set; } = "contains";
    public string? Pattern { get; set; }
    public string? Reply { get; set; }
    public bool Close { get; set; }
}

public sealed class WebSocketSettings
{
    public string? Greeting { get; set; }
    public List<WebSocketRuleSetting> Rules { get; set; } = [];
    public string Otherwise { get; set; } = "echo";
    public int IntervalSeconds { get; set; }
    public string? IntervalMessage { get; set; }
    public int IdleSeconds { get; set; } = 60;
    public int MaxMinutes { get; set; } = 10;
}

/// <summary>Turns the request into a WebSocket that echoes, or answers messages by rules, and can push a message on a timer.</summary>
public sealed class WebSocketProcessor(ScribanRenderer renderer) : Processor<WebSocketSettings>
{
    public const string TypeName = "websocket";

    public override string Type => TypeName;
    public override string Name => "WebSocket";
    public override string Category => ProcessorCategories.Protocols;
    public override bool IsBodyWriter => true;
    public override string Description => "Accepts a WebSocket and echoes messages, or answers them by rules. Can greet on connect and push a message on a timer.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Template("greeting", "Send on connect", "", "Optional Scriban; sees the upgrade request."),
        new ProcessorField("rules", "Replies", ProcessorFieldKinds.Rows,
            new JsonArray(new JsonObject { ["match"] = "equals", ["pattern"] = "ping", ["reply"] = "pong", ["close"] = false }),
            "The first rule that fits answers. Replies are Scriban and see message.text and message.json. Close ends the connection after replying.",
            Columns:
            [
                Field.Select("match", "When the message", ["equals=Equals", "contains=Contains", "regex=Matches regex", "json=Has JSON field", "any=Is anything"]),
                Field.Text("pattern", "Text, regex or field", ""),
                Field.ScribanBlock("reply", "Reply (Scriban)", ""),
                Field.Switch("close", "Close", false),
            ]),
        Field.Select("otherwise", "When no rule fits", ["echo=Echo it back", "ignore=Send nothing", "close=Close the connection"]),
        Field.Number("intervalSeconds", "Push every (seconds)", 0, 0, 3600, "0 for never."),
        Field.Template("intervalMessage", "Pushed message", "{ \"tick\": {{ tick }}, \"at\": \"{{ date.now }}\" }", "Scriban; tick counts from 1."),
        Field.Number("idleSeconds", "Close when quiet for (seconds)", 60, 1, 3600),
        Field.Number("maxMinutes", "Close after (minutes)", 10, 1, 60),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, WebSocketSettings settings, CancellationToken cancellationToken)
    {
        var isUpgrade = context.Request.Headers.GetValueOrDefault("upgrade")?.Contains("websocket", StringComparison.OrdinalIgnoreCase) == true;
        if (!isUpgrade)
        {
            if (context.Mode == RunMode.Preview)
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                context.Response.SetBody("This step answers WebSocket connections. Connect with a WebSocket client (ws://) to try it; we keep a transcript in History.");
                context.StepNote = "Not a WebSocket upgrade, so nothing to run here";
                return Task.CompletedTask;
            }

            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["errorMessage"] = "This path takes WebSocket connections. Connect with ws:// or wss://." }));
            context.Stop("Not a WebSocket upgrade");
            return Task.CompletedTask;
        }

        // Check the patterns now, so a bad regex fails the step instead of the connection.
        var rules = settings.Rules.Select((r, i) =>
        {
            Regex? regex = null;
            if (r.Match == "regex")
            {
                try
                {
                    regex = new Regex(r.Pattern ?? string.Empty, RegexOptions.None, TimeSpan.FromMilliseconds(250));
                }
                catch (ArgumentException ex)
                {
                    throw new ProcessorException($"Rule {i + 1}'s regex doesn't work: {ex.Message}");
                }
            }

            return (Rule: r, Regex: regex);
        }).ToList();

        var greeting = string.IsNullOrWhiteSpace(settings.Greeting) ? null : renderer.Render(settings.Greeting, context);
        context.Response.StatusCode = StatusCodes.Status101SwitchingProtocols;
        context.Response.WebSocket = new WebSocketPlan
        {
            Greeting = greeting,
            IdleTimeout = TimeSpan.FromSeconds(Math.Clamp(settings.IdleSeconds, 1, 3600)),
            MaxDuration = TimeSpan.FromMinutes(Math.Clamp(settings.MaxMinutes, 1, 60)),
            Interval = TimeSpan.FromSeconds(Math.Clamp(settings.IntervalSeconds, 0, 3600)),
            Tick = settings.IntervalSeconds > 0 && !string.IsNullOrWhiteSpace(settings.IntervalMessage)
                ? n => renderer.Render(settings.IntervalMessage!, context, new Dictionary<string, object?> { ["tick"] = n })
                : null,
            Reply = text => Reply(context, settings, rules, text),
        };
        context.StepNote = $"Upgrading to a WebSocket with {settings.Rules.Count} rule(s); otherwise {settings.Otherwise}";
        return Task.CompletedTask;
    }

    private WebSocketReply Reply(ProcessorContext context, WebSocketSettings settings, List<(WebSocketRuleSetting Rule, Regex? Regex)> rules, string text)
    {
        var json = ScribanRenderer.ParseJson(text);
        foreach (var (rule, regex) in rules)
        {
            var pattern = rule.Pattern ?? string.Empty;
            var fits = rule.Match switch
            {
                "equals" => text.Trim() == pattern.Trim(),
                "contains" => text.Contains(pattern, StringComparison.Ordinal),
                "regex" => regex!.IsMatch(text),
                "json" => HasField(text, pattern),
                _ => true,
            };
            if (!fits)
            {
                continue;
            }

            var message = new ScriptObject { ["text"] = text, ["json"] = json };
            var reply = renderer.Render(rule.Reply ?? string.Empty, context, new Dictionary<string, object?> { ["message"] = message });
            return new WebSocketReply(reply, rule.Close);
        }

        return settings.Otherwise switch
        {
            "ignore" => WebSocketReply.None,
            "close" => new WebSocketReply(null, Close: true),
            _ => new WebSocketReply(text),
        };
    }

    /// <summary>True when the message is JSON with a value at a dotted path such as type or data.id.</summary>
    private static bool HasField(string text, string path)
    {
        try
        {
            JsonNode? node = JsonNode.Parse(text);
            foreach (var part in path.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                node = node is JsonObject obj ? obj[part] : null;
            }

            return node is not null;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
