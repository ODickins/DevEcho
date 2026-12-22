using System.Text.Json.Nodes;
using DevEcho.Server.Messages;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class PostToInboxSettings
{
    public string? Channel { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string Body { get; set; } = "{{ request.body }}";
    public List<HeaderSetting> Details { get; set; } = [];
    public string? SaveAs { get; set; } = "posted";
}

/// <summary>Posts a message of any kind to the Inbox's Messages tab, so a mock of an SMS or push API shows what it was asked to send.</summary>
public sealed class PostToInboxProcessor(ScribanRenderer renderer, MessageInbox inbox) : Processor<PostToInboxSettings>
{
    public const string TypeName = "post-to-inbox";

    public override string Type => TypeName;
    public override string Name => "Post to inbox";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Posts a message to our Inbox: a fake SMS, a push notification, a queue message or any event.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.ScribanLine("channel", "Channel", "", "What kind of message it is, such as SMS or Push. The Inbox filters by it. Scriban allowed.") with { Required = true },
        Field.ScribanLine("title", "Title (optional)", "", "Empty shows the channel and who it went to. Scriban allowed."),
        Field.ScribanLine("from", "From (optional)", "", "Scriban allowed, such as {{ request.json.from }}."),
        Field.ScribanLine("to", "To (optional)", "", "Scriban allowed, such as {{ request.json.to }}."),
        Field.Template("body", "Body", "{{ request.body }}", "The message, as text, JSON or XML. Scriban, so you can pick parts of the request.") with { Required = true },
        new("details", "Details (optional)", ProcessorFieldKinds.Rows, new JsonArray(),
            "Extra values to show beside the message, such as what it cost. Values are templates. A value that renders empty is left out.",
            Columns: [Field.Text("name", "Name", ""), Field.ScribanLine("value", "Value", "")]),
        Field.SaveAs("posted", "Later steps read the result as vars.<name>: id, channel and faked."),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, PostToInboxSettings settings, CancellationToken cancellationToken)
    {
        var message = new NewMessage(
            Render(settings.Channel, context) ?? throw new ProcessorException("Channel came out empty."),
            renderer.Render(settings.Body, context),
            TypeName)
        {
            Title = Render(settings.Title, context),
            From = Render(settings.From, context),
            To = Render(settings.To, context),
            Details = settings.Details
                .Where(d => !string.IsNullOrWhiteSpace(d.Name))
                .Select(d => new MessageDetail(d.Name.Trim(), renderer.Render(d.Value, context)))
                .Where(d => !string.IsNullOrWhiteSpace(d.Value))
                .ToList(),
        };

        // The template helper runs the steps before the one being edited, again and again: it must not fill the Inbox.
        Guid? id = context.Mode == RunMode.Preview ? null : await inbox.PostAsync(message, context, cancellationToken);
        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
        {
            ["id"] = (id ?? Guid.CreateVersion7()).ToString(),
            ["channel"] = message.Channel,
            ["faked"] = id is null,
        });
        context.StepNote = id is null ? $"Faked posting to our Inbox, {message.Channel}" : $"Posted to our Inbox, {message.Channel}";
    }

    private string? Render(string? template, ProcessorContext context)
    {
        var text = string.IsNullOrWhiteSpace(template) ? string.Empty : renderer.Render(template, context).Trim();
        return text.Length == 0 ? null : text;
    }
}
