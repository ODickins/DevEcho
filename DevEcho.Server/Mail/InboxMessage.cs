namespace DevEcho.Server.Mail;

/// <summary>One email received by the SMTP listener (or delivered by a Send email step). Ids are UUIDv7, so newest sorts last.</summary>
public sealed class InboxMessage : IInboxItem
{
    public Guid Id { get; set; }

    public DateTime ReceivedAt { get; set; }

    public bool IsRead { get; set; }

    /// <summary>The From header, as written ("Name &lt;address&gt;").</summary>
    public string? From { get; set; }

    /// <summary>The To header.</summary>
    public string? To { get; set; }

    /// <summary>The Cc header.</summary>
    public string? Cc { get; set; }

    /// <summary>Envelope recipients (RCPT TO), comma separated. Includes Bcc recipients the headers don't show.</summary>
    public string Recipients { get; set; } = string.Empty;

    /// <summary>Envelope sender (MAIL FROM).</summary>
    public string? EnvelopeFrom { get; set; }

    public string Subject { get; set; } = string.Empty;

    public string? MessageId { get; set; }

    /// <summary>Where it came from: the client's IP address, or "send-email" for a Send email step.</summary>
    public string? Source { get; set; }

    /// <summary>Size of the raw message in bytes.</summary>
    public long Size { get; set; }

    public bool HasHtml { get; set; }

    public int AttachmentCount { get; set; }

    public string? TextBody { get; set; }

    public string? HtmlBody { get; set; }

    /// <summary>The message exactly as received (RFC 822 / .eml).</summary>
    public byte[] Raw { get; set; } = [];
}
