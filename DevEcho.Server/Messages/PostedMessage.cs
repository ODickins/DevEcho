using DevEcho.Server.Mail;

namespace DevEcho.Server.Messages;

/// <summary>
/// A message a flow posted to our Inbox: a fake SMS, a queue message, any event. Kept beside the inbox's mail, with the
/// same retention. Ids are UUIDv7, so newest sorts last.
/// </summary>
public sealed class PostedMessage : IInboxItem
{
    public Guid Id { get; set; }

    public DateTime ReceivedAt { get; set; }

    public bool IsRead { get; set; }

    /// <summary>What kind of message it is ("SMS"), or the queue or topic it was published to. The Inbox filters by it.</summary>
    public string Channel { get; set; } = string.Empty;

    public string? Title { get; set; }

    public string? From { get; set; }

    public string? To { get; set; }

    /// <summary>What put it here: "post-to-inbox", "publish-message" or "sample".</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>For a Publish message step: the broker it stands in for, as stored in the step ("rabbitmq").</summary>
    public string? Broker { get; set; }

    /// <summary>The request that caused it; History has the same id on its entry. Null for a sample.</summary>
    public string? RequestId { get; set; }

    public Guid? FlowId { get; set; }

    /// <summary>The flow's name when it was posted, so it still reads well after the flow is gone.</summary>
    public string? FlowName { get; set; }

    /// <summary>Size of the body in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Extra values shown beside the message, as a JSON array of { name, value }.</summary>
    public string? Details { get; set; }

    public string Body { get; set; } = string.Empty;
}
