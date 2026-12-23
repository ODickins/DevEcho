using DevEcho.Server.Admin;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DevEcho.Server.Mail;

public sealed record MailSummaryDto(
    Guid Id, DateTime ReceivedAt, bool IsRead, string? From, string? To, string Recipients, string Subject,
    long Size, bool HasHtml, int AttachmentCount, string? Preview);

/// <param name="Page">The page these are from, when a page number was asked for: the last one when that is past the end.</param>
public sealed record MailPageDto(IReadOnlyList<MailSummaryDto> Items, Guid? NextBeforeId, int Total, int Unread, int? Page = null);

public sealed record MailHeaderDto(string Name, string Value);

public sealed record MailAttachmentDto(int Index, string FileName, string ContentType, long Size, string? ContentId, bool Inline);

public sealed record MailDetailDto(
    Guid Id, DateTime ReceivedAt, string? From, string? To, string? Cc, string Recipients, string? EnvelopeFrom,
    string Subject, string? MessageId, DateTimeOffset? Date, string? Source, long Size,
    string? TextBody, bool HasHtml, IReadOnlyList<MailHeaderDto> Headers, IReadOnlyList<MailAttachmentDto> Attachments,
    Guid? NewerId, Guid? OlderId);

/// <param name="Port">Port we listen on inside the container.</param>
/// <param name="PublicHost">Host apps should use (DevEcho:Smtp:PublicHost), or null for localhost.</param>
/// <param name="PublicPort">Port apps should use: DevEcho:Smtp:PublicPort, or <paramref name="Port"/>.</param>
public sealed record MailInfoDto(
    bool Enabled, int Port, string? PublicHost, int PublicPort, bool Listening, string? Error, TimeSpan Retention, int MaxMessageSize,
    bool StartTls, string? TlsError, SmtpCertificateInfo? Certificate);

public sealed record MailUnreadDto(int Unread);

/// <summary>The Inbox API, under {AdminPath}/api/mail.</summary>
public static partial class MailApi
{
    /// <summary>Search scopes offered by the Inbox page.</summary>
    public static readonly string[] SearchFields = ["all", "recipient", "sender", "subject", "body"];

    public static IEndpointRouteBuilder MapMailApi(this IEndpointRouteBuilder app, string adminPath)
    {
        var mail = app.MapGroup(adminPath + "/api/mail");

        mail.MapGet("/info", (IOptions<MailOptions> options, SmtpListenerStatus status) =>
        {
            var o = options.Value;
            return new MailInfoDto(o.Enabled, o.Port, string.IsNullOrWhiteSpace(o.PublicHost) ? null : o.PublicHost.Trim(), o.PublicPort ?? o.Port, status.Listening, status.Error, o.Retention, o.MaxMessageSize,
                o.StartTls && status.Certificate is not null, status.TlsError, status.Certificate);
        });

        // Our development CA, to add to a developer machine's trust store. Then every certificate it issues is trusted.
        mail.MapGet("/ca.crt", (SmtpListenerStatus status) => status.CaPem is null
            ? NotFound("We only have a CA certificate when we issue our own. This server uses a mounted certificate, or STARTTLS is off.")
            : Results.File(System.Text.Encoding.ASCII.GetBytes(status.CaPem), "application/x-x509-ca-cert", "devecho-ca.crt"));

        mail.MapGet("/unread", async (MailDbContext db, CancellationToken ct) =>
            new MailUnreadDto(await db.Messages.CountAsync(m => !m.IsRead, ct)));

        mail.MapGet("/", async (MailDbContext db, string? search, string? field, Guid? beforeId, Guid? upToId, int? page, int? take, CancellationToken ct) =>
        {
            if (field is not null && !SearchFields.Contains(field))
            {
                return Error($"field must be one of: {string.Join(", ", SearchFields)}.");
            }

            var pageSize = Math.Clamp(take ?? 50, 1, 500);
            var query = Search(db.Messages.AsNoTracking(), search, field);
            // Numbered pages shift down with every new arrival, so whoever pages through them can pin the newest one.
            if (upToId is { } upTo)
            {
                query = query.Where(m => m.Id <= upTo);
            }

            var total = await query.CountAsync(ct);
            var (shownPage, skip) = PageNumbers.Locate(page, total, pageSize);
            var unread = await db.Messages.CountAsync(m => !m.IsRead, ct);

            if (beforeId is { } before)
            {
                query = query.Where(m => m.Id < before);
            }

            var rows = await query
                .OrderByDescending(m => m.Id)
                .Skip(skip)
                .Take(pageSize + 1)
                .Select(m => new
                {
                    m.Id, m.ReceivedAt, m.IsRead, m.From, m.To, m.Recipients, m.Subject, m.Size, m.HasHtml, m.AttachmentCount,
                    Preview = m.TextBody == null ? null : m.TextBody.Substring(0, 300),
                })
                .ToListAsync(ct);

            var hasMore = rows.Count > pageSize;
            if (hasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            var items = rows.Select(m => new MailSummaryDto(
                m.Id, m.ReceivedAt, m.IsRead, m.From, m.To, m.Recipients, m.Subject, m.Size, m.HasHtml, m.AttachmentCount,
                Preview(m.Preview))).ToList();
            return Results.Ok(new MailPageDto(items, hasMore ? items[^1].Id : null, total, unread, shownPage));
        });

        mail.MapGet("/{id:guid}", async (Guid id, string? search, string? field, MailDbContext db, CancellationToken ct) =>
        {
            var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null)
            {
                return NotFound();
            }

            if (!m.IsRead)
            {
                await db.Messages.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, true), ct);
            }

            var message = await MailInbox.ParseAsync(m.Raw, ct);
            var headers = message.Headers.Select(h => new MailHeaderDto(h.Field, h.Value)).ToList();
            var attachments = MailInbox.Attachments(message).Select((p, i) => ToDto(p, i)).ToList();

            // Newer and Older stay within the search the list was showing.
            var scope = Search(db.Messages.AsNoTracking(), search, field);
            var newerId = await scope.Where(x => x.Id > id).OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var olderId = await scope.Where(x => x.Id < id).OrderByDescending(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

            return Results.Ok(new MailDetailDto(
                m.Id, m.ReceivedAt, m.From, m.To, m.Cc, m.Recipients, m.EnvelopeFrom, m.Subject, m.MessageId,
                message.Headers.Contains(HeaderId.Date) ? message.Date : null, m.Source, m.Size,
                m.TextBody, m.HasHtml, headers, attachments, newerId, olderId));
        });

        // The HTML body for the sandboxed preview frame. The CSP sandbox stops scripts, forms and navigation even if
        // someone opens this URL directly; cid: images point at the message's own parts.
        mail.MapGet("/{id:guid}/html", async (Guid id, bool? remote, HttpContext http, MailDbContext db, CancellationToken ct) =>
        {
            var html = await db.Messages.Where(x => x.Id == id).Select(x => new { x.HtmlBody }).FirstOrDefaultAsync(ct);
            if (html is null)
            {
                return NotFound();
            }

            var body = CidPattern().Replace(html.HtmlBody ?? string.Empty,
                match => $"{match.Groups["q"].Value}{adminPath}/api/mail/{id}/cid/{Uri.EscapeDataString(match.Groups["cid"].Value)}");
            // Remote pictures, styles and fonts load only when asked (?remote=true): a tracking pixel would tell the
            // sender when, and from where, the mail was read.
            http.Response.Headers.ContentSecurityPolicy = remote == true
                ? "sandbox; default-src 'none'; img-src * data:; style-src 'unsafe-inline' *; font-src * data:; frame-ancestors 'self'"
                : "sandbox; default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; font-src data:; frame-ancestors 'self'";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Content(body, "text/html; charset=utf-8");
        });

        mail.MapGet("/{id:guid}/cid/{contentId}", async (Guid id, string contentId, MailDbContext db, CancellationToken ct) =>
        {
            var raw = await db.Messages.Where(x => x.Id == id).Select(x => x.Raw).FirstOrDefaultAsync(ct);
            if (raw is null)
            {
                return NotFound();
            }

            var message = await MailInbox.ParseAsync(raw, ct);
            var part = message.BodyParts.OfType<MimePart>().FirstOrDefault(p => string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase));
            return part is null ? NotFound() : await PartResult(part, download: false, ct);
        });

        // The raw message: shown in the Raw tab, or downloaded as an .eml file with ?download=true.
        mail.MapGet("/{id:guid}/raw", async (Guid id, bool? download, MailDbContext db, CancellationToken ct) =>
        {
            var m = await db.Messages.Where(x => x.Id == id).Select(x => new { x.Raw, x.Subject }).FirstOrDefaultAsync(ct);
            if (m is null)
            {
                return NotFound();
            }

            return download == true
                ? Results.File(m.Raw, "message/rfc822", SafeFileName(m.Subject, "message") + ".eml")
                : Results.Bytes(m.Raw, "text/plain; charset=utf-8");
        });

        mail.MapGet("/{id:guid}/attachments/{index:int}", async (Guid id, int index, bool? inline, MailDbContext db, CancellationToken ct) =>
        {
            var raw = await db.Messages.Where(x => x.Id == id).Select(x => x.Raw).FirstOrDefaultAsync(ct);
            if (raw is null)
            {
                return NotFound();
            }

            var attachments = MailInbox.Attachments(await MailInbox.ParseAsync(raw, ct));
            return index < 0 || index >= attachments.Count
                ? NotFound("We couldn't find that attachment.")
                : await PartResult(attachments[index], download: inline != true, ct);
        });

        mail.MapPost("/{id:guid}/unread", async (Guid id, MailDbContext db, CancellationToken ct) =>
            await db.Messages.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, false), ct) == 0
                ? NotFound()
                : Results.NoContent());

        // Drops a sample message into the inbox, so the page can be tried before any app is wired up.
        mail.MapPost("/sample", async (MailInbox inbox, CancellationToken ct) =>
        {
            var id = await inbox.SaveAsync(SampleMessage(), "sample", ct);
            return Results.Ok(new { id });
        });

        mail.MapPost("/read-all", async (MailDbContext db, CancellationToken ct) =>
        {
            await db.Messages.Where(x => !x.IsRead).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, true), ct);
            return Results.NoContent();
        });

        mail.MapDelete("/{id:guid}", async (Guid id, MailDbContext db, CancellationToken ct) =>
            await db.Messages.Where(x => x.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : Results.NoContent());

        mail.MapDelete("/", async (MailDbContext db, CancellationToken ct) =>
        {
            var deleted = await db.Messages.ExecuteDeleteAsync(ct);
            return Results.Ok(new { deleted });
        });

        return app;
    }

    private static MimeMessage SampleMessage()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sample app", "app@example.test"));
        message.To.Add(new MailboxAddress("Test user", "user@example.test"));
        message.Subject = "Welcome aboard";
        var body = new BodyBuilder
        {
            TextBody = "Hi there,\n\nThis is a sample message we put in the inbox so you can see how mail looks here.\n\nPoint your app's SMTP settings at this server and its real messages will land here instead.\n",
            HtmlBody = """
                <div style="font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;max-width:560px;margin:0 auto;padding:32px;color:#1c2024">
                  <h1 style="font-size:22px;margin:0 0 16px">Welcome aboard</h1>
                  <p style="line-height:1.6">Hi there,</p>
                  <p style="line-height:1.6">This is a sample message we put in the inbox so you can see how mail looks here.</p>
                  <p style="margin:28px 0"><a href="https://example.test" style="background:#3e63dd;color:#fff;padding:12px 20px;border-radius:6px;text-decoration:none">Get started</a></p>
                  <p style="line-height:1.6;color:#60646c;font-size:13px">Point your app's SMTP settings at this server and its real messages will land here instead.</p>
                </div>
                """,
        };
        body.Attachments.Add("sample.txt", "A sample attachment."u8.ToArray(), new ContentType("text", "plain"));
        message.Body = body.ToMessageBody();
        return message;
    }

    private static IQueryable<InboxMessage> Search(IQueryable<InboxMessage> query, string? search, string? field)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return query;
        }

        // LIKE is case-insensitive for ASCII in SQLite. % and _ in the term are matched literally.
        var pattern = "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return (field ?? "all") switch
        {
            "recipient" => query.Where(m =>
                EF.Functions.Like(m.To ?? "", pattern, "\\") || EF.Functions.Like(m.Cc ?? "", pattern, "\\") || EF.Functions.Like(m.Recipients, pattern, "\\")),
            "sender" => query.Where(m => EF.Functions.Like(m.From ?? "", pattern, "\\") || EF.Functions.Like(m.EnvelopeFrom ?? "", pattern, "\\")),
            "subject" => query.Where(m => EF.Functions.Like(m.Subject, pattern, "\\")),
            "body" => query.Where(m => EF.Functions.Like(m.TextBody ?? "", pattern, "\\") || EF.Functions.Like(m.HtmlBody ?? "", pattern, "\\")),
            _ => query.Where(m =>
                EF.Functions.Like(m.To ?? "", pattern, "\\") || EF.Functions.Like(m.Cc ?? "", pattern, "\\") || EF.Functions.Like(m.Recipients, pattern, "\\")
                || EF.Functions.Like(m.From ?? "", pattern, "\\") || EF.Functions.Like(m.EnvelopeFrom ?? "", pattern, "\\")
                || EF.Functions.Like(m.Subject, pattern, "\\")
                || EF.Functions.Like(m.TextBody ?? "", pattern, "\\") || EF.Functions.Like(m.HtmlBody ?? "", pattern, "\\")),
        };
    }

    private static MailAttachmentDto ToDto(MimePart part, int index)
    {
        var name = part.FileName ?? (part.ContentId is { } cid ? cid : $"part-{index + 1}");
        return new MailAttachmentDto(index, name, part.ContentType.MimeType, Measure(part), part.ContentId,
            part.ContentDisposition?.Disposition == ContentDisposition.Inline || (part.ContentDisposition is null && part.ContentId is not null));
    }

    private static long Measure(MimePart part)
    {
        if (part.Content is null)
        {
            return 0;
        }

        using var stream = new MemoryStream();
        part.Content.DecodeTo(stream);
        return stream.Length;
    }

    private static async Task<IResult> PartResult(MimePart part, bool download, CancellationToken ct)
    {
        var stream = new MemoryStream();
        if (part.Content is not null)
        {
            await part.Content.DecodeToAsync(stream, ct);
        }

        stream.Position = 0;

        // The sender chose the content type: only harmless types are shown inline; HTML, SVG and the rest download.
        var type = part.ContentType.MimeType;
        var safe = AdminGuard.IsSafeInline(type);
        return download || !safe
            ? Results.File(stream, safe ? type : "application/octet-stream", part.FileName ?? "attachment")
            : Results.Stream(stream, type);
    }

    private static string? Preview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var flat = WhitespacePattern().Replace(text, " ").Trim();
        return flat.Length <= 160 ? flat : flat[..160] + "…";
    }

    private static string SafeFileName(string? name, string fallback)
    {
        var cleaned = new string((name ?? string.Empty).Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80];
        }

        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static IResult NotFound(string message = "We couldn't find that message. It may have been deleted or cleaned up.") =>
        Results.Json(new { errorMessage = message }, statusCode: StatusCodes.Status404NotFound);

    private static IResult Error(string message) =>
        Results.Json(new { errorMessage = message }, statusCode: StatusCodes.Status400BadRequest);

    [GeneratedRegex(@"(?<q>[""'(]\s*)cid:(?<cid>[^""')\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CidPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
