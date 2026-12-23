using DevEcho.Server.Admin;
using System.Text.RegularExpressions;
using DevEcho.Server.Data;
using DevEcho.Server.Mail;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Messages;

public sealed record PostedMessageSummaryDto(
    Guid Id, DateTime ReceivedAt, bool IsRead, string Channel, string? Title, string? From, string? To,
    string Source, string? Broker, string? FlowName, long Size, string? Preview);

/// <param name="Total">Messages the filter matches.</param>
/// <param name="Unread">Unread messages in every channel, for the tab.</param>
/// <param name="Page">The page these are from, when a page number was asked for: the last one when that is past the end.</param>
public sealed record PostedMessagePageDto(IReadOnlyList<PostedMessageSummaryDto> Items, Guid? NextBeforeId, int Total, int Unread, int? Page = null);

/// <param name="HistoryId">The request's entry in History; null while it's still being written, after cleanup, and for tests, which History doesn't record.</param>
/// <param name="FlowId">Null once the flow is deleted.</param>
public sealed record PostedMessageDetailDto(
    Guid Id, DateTime ReceivedAt, string Channel, string? Title, string? From, string? To, string Source, string? Broker,
    Guid? HistoryId, Guid? FlowId, string? FlowName, long Size, string Body, IReadOnlyList<MessageDetail> Details,
    Guid? NewerId, Guid? OlderId);

public sealed record MessageChannelDto(string Name, int Count, int Unread);

public sealed record MessagesUnreadDto(int Unread);

/// <summary>The API behind the Inbox's Messages tab, under {AdminPath}/api/messages.</summary>
public static partial class MessagesApi
{
    public static IEndpointRouteBuilder MapMessagesApi(this IEndpointRouteBuilder app, string adminPath)
    {
        var messages = app.MapGroup(adminPath + "/api/messages");

        messages.MapGet("/unread", async (MailDbContext db, CancellationToken ct) =>
            new MessagesUnreadDto(await db.PostedMessages.CountAsync(m => !m.IsRead, ct)));

        messages.MapGet("/channels", async (MailDbContext db, CancellationToken ct) =>
            await db.PostedMessages
                .GroupBy(m => m.Channel)
                .Select(g => new MessageChannelDto(g.Key, g.Count(), g.Count(m => !m.IsRead)))
                .ToListAsync(ct) is var channels
                ? channels.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList()
                : []);

        messages.MapGet("/", async (MailDbContext db, string? search, string? channel, Guid? beforeId, Guid? upToId, int? page, int? take, CancellationToken ct) =>
        {
            var pageSize = Math.Clamp(take ?? 50, 1, 500);
            var query = Filter(db.PostedMessages.AsNoTracking(), search, channel);
            // Numbered pages shift down with every new arrival, so whoever pages through them can pin the newest one.
            if (upToId is { } upTo)
            {
                query = query.Where(m => m.Id <= upTo);
            }

            var total = await query.CountAsync(ct);
            var (shownPage, skip) = PageNumbers.Locate(page, total, pageSize);
            var unread = await db.PostedMessages.CountAsync(m => !m.IsRead, ct);

            if (beforeId is { } before)
            {
                query = query.Where(m => m.Id < before);
            }

            var rows = await query
                .OrderByDescending(m => m.Id)
                .Skip(skip)
                .Take(pageSize + 1)
                .Select(m => new PostedMessageSummaryDto(
                    m.Id, m.ReceivedAt, m.IsRead, m.Channel, m.Title, m.From, m.To, m.Source, m.Broker, m.FlowName, m.Size, m.Body.Substring(0, 300)))
                .ToListAsync(ct);

            var hasMore = rows.Count > pageSize;
            var items = rows.Take(pageSize).Select(m => m with { Preview = Preview(m.Preview) }).ToList();
            return new PostedMessagePageDto(items, hasMore ? items[^1].Id : null, total, unread, shownPage);
        });

        messages.MapGet("/{id:guid}", async (Guid id, string? search, string? channel, MailDbContext db, DevEchoDbContext main, CancellationToken ct) =>
        {
            var m = await db.PostedMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null)
            {
                return NotFound();
            }

            if (!m.IsRead)
            {
                await db.PostedMessages.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, true), ct);
            }

            // Newer and Older stay within the filter the list was showing.
            var scope = Filter(db.PostedMessages.AsNoTracking(), search, channel);
            var newerId = await scope.Where(x => x.Id > id).OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var olderId = await scope.Where(x => x.Id < id).OrderByDescending(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

            Guid? historyId = m.RequestId is null
                ? null
                : await main.History.Where(h => h.RequestId == m.RequestId && h.Kind == HistoryKinds.Request).Select(h => (Guid?)h.Id).FirstOrDefaultAsync(ct);
            var flowExists = m.FlowId is { } flowId && await main.Flows.AnyAsync(f => f.Id == flowId, ct);

            return Results.Ok(new PostedMessageDetailDto(
                m.Id, m.ReceivedAt, m.Channel, m.Title, m.From, m.To, m.Source, m.Broker, historyId, flowExists ? m.FlowId : null, m.FlowName,
                m.Size, m.Body, MessageInbox.ReadDetails(m.Details), newerId, olderId));
        });

        messages.MapPost("/{id:guid}/unread", async (Guid id, MailDbContext db, CancellationToken ct) =>
            await db.PostedMessages.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, false), ct) == 0
                ? NotFound()
                : Results.NoContent());

        // Posts a made-up text message, so the page can be tried before any flow posts to it.
        messages.MapPost("/sample", async (MessageInbox inbox, CancellationToken ct) =>
        {
            var id = await inbox.PostAsync(new NewMessage("SMS", "Your verification code is 481920. It expires in 10 minutes.", "sample")
            {
                From = "Sample app",
                To = "+44 7700 900123",
                Details = [new MessageDetail("Parts", "1")],
            }, null, ct);
            return new { id };
        });

        messages.MapPost("/read-all", async (MailDbContext db, CancellationToken ct) =>
        {
            await db.PostedMessages.Where(x => !x.IsRead).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsRead, true), ct);
            return Results.NoContent();
        });

        messages.MapDelete("/{id:guid}", async (Guid id, MailDbContext db, CancellationToken ct) =>
            await db.PostedMessages.Where(x => x.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : Results.NoContent());

        messages.MapDelete("/", async (MailDbContext db, CancellationToken ct) => new { deleted = await db.PostedMessages.ExecuteDeleteAsync(ct) });

        return app;
    }

    private static IQueryable<PostedMessage> Filter(IQueryable<PostedMessage> query, string? search, string? channel)
    {
        if (!string.IsNullOrWhiteSpace(channel))
        {
            query = query.Where(m => m.Channel == channel);
        }

        if (string.IsNullOrWhiteSpace(search))
        {
            return query;
        }

        // LIKE is case-insensitive for ASCII in SQLite. % and _ in the term are matched literally.
        var pattern = "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return query.Where(m =>
            EF.Functions.Like(m.Channel, pattern, "\\") || EF.Functions.Like(m.Title ?? "", pattern, "\\")
            || EF.Functions.Like(m.From ?? "", pattern, "\\") || EF.Functions.Like(m.To ?? "", pattern, "\\")
            || EF.Functions.Like(m.FlowName ?? "", pattern, "\\") || EF.Functions.Like(m.Body, pattern, "\\"));
    }

    private static string? Preview(string? text)
    {
        var flat = Whitespace().Replace(text ?? string.Empty, " ").Trim();
        return flat.Length == 0 ? null : flat.Length <= 160 ? flat : flat[..160] + "…";
    }

    private static IResult NotFound() =>
        Results.Json(new { errorMessage = "We couldn't find that message. It may have been deleted or cleaned up." }, statusCode: StatusCodes.Status404NotFound);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
