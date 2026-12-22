using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace DevEcho.Server.Mail;

/// <summary>Parses incoming mail with MimeKit and stores it in the inbox.</summary>
public sealed class MailInbox(IDbContextFactory<MailDbContext> dbFactory, TimeProvider timeProvider)
{
    /// <summary>Raised after a message is stored, with its id.</summary>
    public event Action<Guid>? Received;

    /// <summary>Stores a raw RFC 822 message as received over SMTP.</summary>
    public async Task<Guid> SaveAsync(byte[] raw, string? envelopeFrom, IEnumerable<string> recipients, string? source, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(raw, writable: false);
        var message = await MimeMessage.LoadAsync(stream, cancellationToken);
        return await StoreAsync(message, raw, envelopeFrom, recipients, source, cancellationToken);
    }

    /// <summary>Stores a message built in-process (the Send email processor's built-in inbox).</summary>
    public async Task<Guid> SaveAsync(MimeMessage message, string? source, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await message.WriteToAsync(stream, cancellationToken);
        var recipients = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).Select(m => m.Address);
        return await StoreAsync(message, stream.ToArray(), message.From.Mailboxes.FirstOrDefault()?.Address, recipients, source, cancellationToken);
    }

    private async Task<Guid> StoreAsync(MimeMessage message, byte[] raw, string? envelopeFrom, IEnumerable<string> recipients, string? source, CancellationToken cancellationToken)
    {
        var entity = new InboxMessage
        {
            Id = OrderedId.New(),
            ReceivedAt = timeProvider.GetUtcNow().UtcDateTime,
            From = Clip(message.From.ToString(), 1000),
            To = Clip(message.To.ToString(), 4000),
            Cc = message.Cc.Count == 0 ? null : Clip(message.Cc.ToString(), 4000),
            Recipients = Clip(string.Join(", ", recipients.Distinct(StringComparer.OrdinalIgnoreCase)), 4000) ?? string.Empty,
            EnvelopeFrom = Clip(envelopeFrom, 1000),
            Subject = Clip(message.Subject, 2000) ?? string.Empty,
            MessageId = Clip(message.MessageId, 1000),
            Source = Clip(source, 64),
            Size = raw.LongLength,
            TextBody = message.TextBody,
            HtmlBody = message.HtmlBody,
            HasHtml = message.HtmlBody is not null,
            AttachmentCount = Attachments(message).Count,
            Raw = raw,
        };

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Messages.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        Received?.Invoke(entity.Id);
        return entity.Id;
    }

    /// <summary>
    /// The parts we list as attachments: everything that isn't the text or HTML body we show, including inline images
    /// an HTML body points at with cid:. The index into this list is the attachment's id in the API.
    /// </summary>
    public static IReadOnlyList<MimePart> Attachments(MimeMessage message)
    {
        var text = message.TextBody is null ? null : message.BodyParts.OfType<TextPart>().FirstOrDefault(p => p.IsPlain && !p.IsAttachment);
        var html = message.HtmlBody is null ? null : message.BodyParts.OfType<TextPart>().FirstOrDefault(p => p.IsHtml && !p.IsAttachment);
        return message.BodyParts
            .OfType<MimePart>()
            .Where(p => !ReferenceEquals(p, text) && !ReferenceEquals(p, html))
            .Where(p => p.IsAttachment || p.FileName is not null || p.ContentId is not null || p is not TextPart)
            .ToList();
    }

    public static async Task<MimeMessage> ParseAsync(byte[] raw, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(raw, writable: false);
        return await MimeMessage.LoadAsync(stream, cancellationToken);
    }

    private static string? Clip(string? value, int length) =>
        string.IsNullOrEmpty(value) ? (value is null ? null : value) : value.Length <= length ? value : value[..length];
}
