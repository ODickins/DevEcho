using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Traffic;

/// <summary>
/// Hands sessions and frames to a background writer, so proxied traffic never waits for SQLite. A session is written
/// when it starts and again as it progresses; the last write wins. The queue is limited by items and by body bytes:
/// past either, progress writes and frames are skipped rather than slow the app down. A session's final write is
/// never skipped (only its bodies are, when bytes run out), so nothing stays "Open" for ever.
/// </summary>
public sealed class TrafficRecorder(IOptions<TrafficOptions> options, TimeProvider timeProvider, ILogger<TrafficRecorder> logger)
{
    /// <summary>Most items waiting to be written before progress writes and frames are skipped.</summary>
    public const int MaxQueued = 20_000;

    /// <summary>Most body and frame bytes waiting to be written (256 MB).</summary>
    public const long MaxQueuedBytes = 256L * 1024 * 1024;

    private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });

    private long _dropped;
    private long _queued;
    private long _bytes;

    public ChannelReader<object> Reader => _queue.Reader;

    public long Dropped => Interlocked.Read(ref _dropped);

    public void Save(TrafficSession session) => Write(session.Snapshot());

    /// <summary>Records a WebSocket frame or server-sent event, until the session reaches MaxFramesPerSession.</summary>
    public void AddFrame(TrafficSession session, string direction, TappedFrame frame)
    {
        var number = session.AddFrame();
        if (number > options.Value.MaxFramesPerSession)
        {
            return;
        }

        Write(new TrafficFrame
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            Sequence = number,
            At = timeProvider.GetUtcNow().UtcDateTime,
            Direction = direction,
            Type = frame.Type,
            Size = frame.Size,
            Truncated = frame.Truncated,
            Payload = frame.Payload,
        });

        // Keep the list's frame count moving while a long-lived socket or stream is open.
        if (number % 25 == 0)
        {
            Save(session);
        }
    }

    private void Write(object item)
    {
        var final = item is TrafficSession { State: not TrafficStates.Open };
        var size = Size(item);
        var full = Interlocked.Read(ref _queued) >= MaxQueued || Interlocked.Read(ref _bytes) + size > MaxQueuedBytes;
        if (full && !final)
        {
            Skipped();
            return;
        }

        if (full && item is TrafficSession session)
        {
            // The final state matters more than the bodies: keep the row, say the bodies weren't kept.
            session.RequestBodyTruncated |= session.RequestBody is { Length: > 0 };
            session.ResponseBodyTruncated |= session.ResponseBody is { Length: > 0 };
            session.RequestBody = null;
            session.ResponseBody = null;
            size = 0;
            Skipped();
        }

        Interlocked.Increment(ref _queued);
        Interlocked.Add(ref _bytes, size);
        _queue.Writer.TryWrite(item);
    }

    /// <summary>The writer calls this for each item it took off the queue.</summary>
    public void Taken(object item)
    {
        Interlocked.Decrement(ref _queued);
        Interlocked.Add(ref _bytes, -Size(item));
    }

    private void Skipped()
    {
        if (Interlocked.Increment(ref _dropped) % 100 == 1)
        {
            logger.LogWarning("Traffic recording can't keep up; we skipped {Count} writes so far", Dropped);
        }
    }

    private static long Size(object item) => item switch
    {
        TrafficSession s => (s.RequestBody?.LongLength ?? 0) + (s.ResponseBody?.LongLength ?? 0),
        TrafficFrame f => f.Payload?.LongLength ?? 0,
        _ => 0,
    };
}

/// <summary>Writes queued sessions and frames to SQLite in batches.</summary>
public sealed class TrafficWriterService(
    TrafficRecorder recorder, IDbContextFactory<TrafficDbContext> dbFactory, ILogger<TrafficWriterService> logger) : BackgroundService
{
    private const int BatchSize = 200;

    // Sessions already inserted; later writes for them are updates. Finished sessions leave the set.
    private readonly HashSet<Guid> _inserted = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = recorder.Reader;
        var batch = new List<object>(BatchSize);
        while (await reader.WaitToReadAsync(stoppingToken))
        {
            batch.Clear();
            while (batch.Count < BatchSize && reader.TryRead(out var item))
            {
                recorder.Taken(item);
                batch.Add(item);
            }

            using var activity = DevEchoTelemetry.StartRoot("traffic write");
            activity?.SetTag(DevEchoTelemetry.BatchSize, batch.Count);
            try
            {
                await WriteAsync(batch, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Usually a row deleted by Clear while its session was still open. Retry one at a time and skip failures.
                logger.LogDebug(ex, "Traffic batch failed; writing one at a time");
                foreach (var item in batch)
                {
                    try
                    {
                        await WriteAsync([item], stoppingToken);
                    }
                    catch (Exception single) when (single is not OperationCanceledException)
                    {
                        if (item is TrafficSession s)
                        {
                            _inserted.Remove(s.Id);
                        }
                    }
                }
            }
        }
    }

    private async Task WriteAsync(IReadOnlyList<object> batch, CancellationToken cancellationToken)
    {
        // The last snapshot of each session in the batch wins.
        var sessions = new Dictionary<Guid, TrafficSession>();
        var frames = new List<TrafficFrame>();
        foreach (var item in batch)
        {
            switch (item)
            {
                case TrafficSession session:
                    sessions[session.Id] = session;
                    break;
                case TrafficFrame frame:
                    frames.Add(frame);
                    break;
            }
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var added = new List<Guid>();
        foreach (var session in sessions.Values)
        {
            if (_inserted.Contains(session.Id))
            {
                db.Sessions.Update(session);
            }
            else
            {
                db.Sessions.Add(session);
                added.Add(session.Id);
            }
        }

        db.Frames.AddRange(frames);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var id in added)
        {
            _inserted.Add(id);
        }

        foreach (var session in sessions.Values.Where(s => s.State != TrafficStates.Open))
        {
            _inserted.Remove(session.Id);
        }
    }
}
