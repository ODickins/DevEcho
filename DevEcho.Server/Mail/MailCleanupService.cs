using DevEcho.Server.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Mail;

/// <summary>Deletes inbox mail and posted messages older than DevEcho:Smtp:Retention, on history cleanup's interval.</summary>
public sealed class MailCleaner(IDbContextFactory<MailDbContext> dbFactory, IOptionsMonitor<MailOptions> options, TimeProvider timeProvider)
{
    private const int DeleteBatchSize = 500;

    public async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        var retention = options.CurrentValue.Retention;
        if (retention <= TimeSpan.Zero)
        {
            return 0;
        }

        var cutoff = timeProvider.GetUtcNow().UtcDateTime - retention;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await CleanupAsync(db.Messages, cutoff, cancellationToken) + await CleanupAsync(db.PostedMessages, cutoff, cancellationToken);
    }

    private static async Task<int> CleanupAsync<T>(DbSet<T> items, DateTime cutoff, CancellationToken cancellationToken) where T : class, IInboxItem
    {
        // Batches, so one big delete never holds SQLite's write lock long enough to time out other writers.
        var total = 0;
        int deleted;
        do
        {
            deleted = await items
                .Where(m => m.ReceivedAt < cutoff)
                .OrderBy(m => m.ReceivedAt)
                .Take(DeleteBatchSize)
                .ExecuteDeleteAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == DeleteBatchSize);

        return total;
    }

    /// <summary>
    /// Deletes the oldest mail, then the oldest posted messages, until each is within <see cref="MailOptions.MaxStoredMessages"/> and
    /// <see cref="MailOptions.MaxStoredBytes"/>. Returns how many messages were deleted.
    /// </summary>
    public async Task<int> TrimAsync(CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (settings.MaxStoredMessages <= 0 && settings.MaxStoredBytes <= 0)
        {
            return 0;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await TrimAsync(db.Messages, settings, cancellationToken) + await TrimAsync(db.PostedMessages, settings, cancellationToken);
    }

    private static async Task<int> TrimAsync<T>(DbSet<T> items, MailOptions settings, CancellationToken cancellationToken) where T : class, IInboxItem
    {
        var total = 0;
        while (true)
        {
            var count = await items.CountAsync(cancellationToken);
            var excess = settings.MaxStoredMessages > 0 ? Math.Max(0, count - settings.MaxStoredMessages) : 0;
            if (excess == 0 && settings.MaxStoredBytes > 0 && count > 1)
            {
                var bytes = await items.SumAsync(m => m.Size, cancellationToken);
                if (bytes > settings.MaxStoredBytes)
                {
                    // Walk the oldest until enough bytes are freed, always keeping the newest message.
                    var over = bytes - settings.MaxStoredBytes;
                    var sizes = await items.OrderBy(m => m.Id).Select(m => m.Size).Take(Math.Min(DeleteBatchSize, count - 1)).ToListAsync(cancellationToken);
                    long freed = 0;
                    foreach (var size in sizes)
                    {
                        excess++;
                        freed += size;
                        if (freed >= over)
                        {
                            break;
                        }
                    }
                }
            }

            if (excess == 0)
            {
                return total;
            }

            // Ids are UUIDv7, so ordering by id is ordering by arrival.
            var deleted = await items.OrderBy(m => m.Id).Take(Math.Min(excess, DeleteBatchSize)).ExecuteDeleteAsync(cancellationToken);
            total += deleted;
            if (deleted == 0)
            {
                return total;
            }
        }
    }

    private int _trimQueued;

    /// <summary>Trims the inbox in the background soon; calls while a trim is pending are merged into it.</summary>
    public void TrimSoon(ILogger logger)
    {
        if (Interlocked.Exchange(ref _trimQueued, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), timeProvider);
                Volatile.Write(ref _trimQueued, 0);
                using var activity = DevEchoTelemetry.StartRoot("inbox trim");
                var deleted = await TrimAsync(CancellationToken.None);
                activity?.SetTag(DevEchoTelemetry.Deleted, deleted);
                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {Count} of the oldest inbox messages to stay within the inbox limits", deleted);
                }
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _trimQueued, 0);
                logger.LogWarning(ex, "Inbox trim failed");
            }
        });
    }
}

public sealed class MailCleanupService(
    MailCleaner cleaner,
    MailInbox inbox,
    MessageInbox messages,
    IOptionsMonitor<DevEchoOptions> devEchoOptions,
    TimeProvider timeProvider,
    ILogger<MailCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = devEchoOptions.CurrentValue.HistoryCleanupInterval;
        if (interval <= TimeSpan.Zero)
        {
            interval = TimeSpan.FromHours(1);
        }

        // New mail and messages can take the inbox past its limits; trim shortly after they arrive rather than on the next tick.
        void OnReceived(Guid _) => cleaner.TrimSoon(logger);
        inbox.Received += OnReceived;
        messages.Received += OnReceived;
        stoppingToken.Register(() =>
        {
            inbox.Received -= OnReceived;
            messages.Received -= OnReceived;
        });

        using var timer = new PeriodicTimer(interval, timeProvider);
        do
        {
            using var activity = DevEchoTelemetry.StartRoot("inbox cleanup");
            try
            {
                await cleaner.TrimAsync(stoppingToken);
                var deleted = await cleaner.CleanupAsync(stoppingToken);
                activity?.SetTag(DevEchoTelemetry.Deleted, deleted);
                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {Count} inbox messages past retention", deleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                activity.Fail(ex);
                logger.LogError(ex, "Inbox cleanup failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
