using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.History;

/// <summary>Writes queued history entries to SQLite in batches.</summary>
public sealed class HistoryWriterService(
    HistoryQueue queue,
    IDbContextFactory<DevEchoDbContext> dbFactory,
    ILogger<HistoryWriterService> logger) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<HistoryEntry>(BatchSize);
        try
        {
            while (await queue.Reader.WaitToReadAsync(stoppingToken))
            {
                while (batch.Count < BatchSize && queue.Reader.TryRead(out var entry))
                {
                    queue.Taken(entry);
                    batch.Add(entry);
                }

                // Not cancelled by shutdown: a batch already taken off the queue is saved, never half-lost.
                await SaveAsync(batch, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: flush what is already queued.
            while (queue.Reader.TryRead(out var entry))
            {
                queue.Taken(entry);
                batch.Add(entry);
            }

            await SaveAsync(batch, CancellationToken.None);
        }
    }

    private async Task SaveAsync(List<HistoryEntry> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return;
        }

        using var activity = DevEchoTelemetry.StartRoot("history write");
        activity?.SetTag(DevEchoTelemetry.BatchSize, batch.Count);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            db.History.AddRange(batch);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            activity.Fail(ex);
            logger.LogError(ex, "Could not save {Count} history entries", batch.Count);
        }
        finally
        {
            batch.Clear();
        }
    }
}
