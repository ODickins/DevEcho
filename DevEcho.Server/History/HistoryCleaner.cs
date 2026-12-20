using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.History;

public sealed class HistoryCleaner(
    IDbContextFactory<DevEchoDbContext> dbFactory,
    IOptionsMonitor<DevEchoOptions> options,
    TimeProvider timeProvider,
    DevEcho.Server.State.StateStore store)
{
    /// <summary>Deletes history older than the retention period. Returns the number of rows deleted.</summary>
    public async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        // Stateful store keys past their Forget after go at the same time.
        await store.RemoveExpiredAsync(dbFactory, cancellationToken);

        var retention = options.CurrentValue.HistoryRetention;
        if (retention <= TimeSpan.Zero)
        {
            return 0;
        }

        var cutoff = timeProvider.GetUtcNow().UtcDateTime - retention;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // Delete in batches. One DELETE over a large backlog (rows carry bodies up to MaxCapturedBodyLength)
        // holds SQLite's single write lock for its whole run, and the history writer would time out behind it.
        var total = 0;
        int deleted;
        do
        {
            deleted = await db.History
                .Where(h => h.Timestamp < cutoff)
                .OrderBy(h => h.Timestamp)
                .Take(DeleteBatchSize)
                .ExecuteDeleteAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == DeleteBatchSize);

        // Files kept by Capture upload follow the same retention.
        do
        {
            deleted = await db.CapturedUploads
                .Where(u => u.CapturedAt < cutoff)
                .OrderBy(u => u.CapturedAt)
                .Take(DeleteBatchSize)
                .ExecuteDeleteAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == DeleteBatchSize);

        return total;
    }

    private const int DeleteBatchSize = 1000;
}

/// <summary>Runs <see cref="HistoryCleaner"/> at startup and then every HistoryCleanupInterval.</summary>
public sealed class HistoryCleanupService(
    HistoryCleaner cleaner,
    IOptionsMonitor<DevEchoOptions> options,
    TimeProvider timeProvider,
    ILogger<HistoryCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.CurrentValue.HistoryCleanupInterval;
        if (interval <= TimeSpan.Zero)
        {
            interval = TimeSpan.FromHours(1);
        }

        using var timer = new PeriodicTimer(interval, timeProvider);
        do
        {
            using var activity = DevEchoTelemetry.StartRoot("history cleanup");
            try
            {
                var deleted = await cleaner.CleanupAsync(stoppingToken);
                activity?.SetTag(DevEchoTelemetry.Deleted, deleted);
                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {Count} history entries older than {Retention}", deleted, options.CurrentValue.HistoryRetention);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                activity.Fail(ex);
                logger.LogError(ex, "History cleanup failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
