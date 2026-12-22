using System.Text;
using System.Text.Json;
using DevEcho.Server.Data;
using DevEcho.Server.Mail;
using DevEcho.Server.Processing;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Messages;

public sealed record MessageDetail(string Name, string Value);

/// <summary>A rendered message on its way to the inbox.</summary>
public sealed record NewMessage(string Channel, string Body, string Source)
{
    public string? Title { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Broker { get; init; }
    public IReadOnlyList<MessageDetail> Details { get; init; } = [];
}

/// <summary>Stores the messages flows post to our Inbox.</summary>
public sealed class MessageInbox(IDbContextFactory<MailDbContext> dbFactory, TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Raised after a message is stored, with its id.</summary>
    public event Action<Guid>? Received;

    /// <param name="context">The run that posted it, so the message can link to its request and flow; null for a sample.</param>
    public async Task<Guid> PostAsync(NewMessage message, ProcessorContext? context, CancellationToken cancellationToken)
    {
        var entity = new PostedMessage
        {
            Id = OrderedId.New(),
            ReceivedAt = timeProvider.GetUtcNow().UtcDateTime,
            Channel = Clip(message.Channel, 200)!,
            Title = Clip(message.Title, 2000),
            From = Clip(message.From, 1000),
            To = Clip(message.To, 4000),
            Source = message.Source,
            Broker = message.Broker,
            RequestId = context?.Request.Id,
            // A test of a flow that isn't saved yet has no id to link to.
            FlowId = context is null || context.Flow.Id == Guid.Empty ? null : context.Flow.Id,
            FlowName = Clip(context?.Flow.Name, 200),
            Size = Encoding.UTF8.GetByteCount(message.Body),
            Details = message.Details.Count == 0 ? null : JsonSerializer.Serialize(message.Details, JsonOptions),
            Body = message.Body,
        };

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.PostedMessages.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        Received?.Invoke(entity.Id);
        return entity.Id;
    }

    public static IReadOnlyList<MessageDetail> ReadDetails(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<MessageDetail>>(json, JsonOptions) ?? [];

    private static string? Clip(string? value, int length)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= length ? text : text[..length];
    }
}
