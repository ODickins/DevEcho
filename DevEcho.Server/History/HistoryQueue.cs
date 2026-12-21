using System.Threading.Channels;
using DevEcho.Server.Data;

namespace DevEcho.Server.History;

/// <summary>
/// Hands history entries to <see cref="HistoryWriterService"/> so mock responses never wait on the database.
/// Bounded twice: by entries, and by the body bytes they carry. Past the byte budget an entry is still kept but its
/// bodies aren't; past the entry limit (database stalled), new entries are dropped and counted, never slowing requests.
/// </summary>
public sealed class HistoryQueue
{
    private readonly Channel<HistoryEntry> _channel = Channel.CreateBounded<HistoryEntry>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private long _bytes;
    private long _dropped;

    /// <summary>Most entries waiting to be written; past this, new ones are dropped.</summary>
    public const int Capacity = 10_000;

    /// <summary>Most body bytes waiting to be written (256 MB); past this, new entries are queued without bodies.</summary>
    public const long MaxQueuedBytes = 256L * 1024 * 1024;

    public ChannelReader<HistoryEntry> Reader => _channel.Reader;

    /// <summary>Entries dropped since start because the queue was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public bool Enqueue(HistoryEntry entry)
    {
        var size = Size(entry);
        if (Interlocked.Add(ref _bytes, size) > MaxQueuedBytes)
        {
            Interlocked.Add(ref _bytes, -size);
            entry.RequestBodyData = null;
            entry.ResponseBodyData = null;
            entry.RequestBodyTruncated = entry.RequestBodySize > 0;
            entry.ResponseBodyTruncated = entry.ResponseBodySize > 0;
            entry.Error = (entry.Error is null ? "" : entry.Error + "\n") + "Bodies not kept: history writes were falling behind.";
        }

        if (_channel.Writer.TryWrite(entry))
        {
            return true;
        }

        Interlocked.Add(ref _bytes, -Size(entry));
        Interlocked.Increment(ref _dropped);
        return false;
    }

    /// <summary>The writer calls this for each entry it took, so the byte budget frees up.</summary>
    public void Taken(HistoryEntry entry) => Interlocked.Add(ref _bytes, -Size(entry));

    public void Complete() => _channel.Writer.TryComplete();

    private static long Size(HistoryEntry entry) => (entry.RequestBodyData?.LongLength ?? 0) + (entry.ResponseBodyData?.LongLength ?? 0);
}
