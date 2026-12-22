using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DevEcho.Server.Data;

/// <summary>
/// UUIDv7 ids that always sort in the order they were made. <see cref="Guid.CreateVersion7()"/> only orders ids by
/// millisecond: two made in the same one sort at random. Use this for rows that are listed or paged by id.
/// </summary>
/// <remarks>
/// The 12 bits after the timestamp count up within a millisecond (RFC 9562 §6.2, method 1). When they run out, or the
/// clock goes back, the timestamp carries on from the last id, so it can run slightly ahead of the clock. The order
/// holds within one process; across restarts it follows the clock.
/// </remarks>
public static class OrderedId
{
    private const int MaxCounter = 0xFFF;

    private static readonly Lock Gate = new();
    private static long _lastMilliseconds;
    private static int _counter;

    public static Guid New() => New(DateTimeOffset.UtcNow);

    /// <param name="now">The clock's time, passed in so tests can hold it still or turn it back.</param>
    public static Guid New(DateTimeOffset now)
    {
        long milliseconds;
        int counter;
        lock (Gate)
        {
            var current = now.ToUnixTimeMilliseconds();
            if (current > _lastMilliseconds)
            {
                _lastMilliseconds = current;
                _counter = 0;
            }
            else if (++_counter > MaxCounter)
            {
                _lastMilliseconds++;
                _counter = 0;
            }

            milliseconds = _lastMilliseconds;
            counter = _counter;
        }

        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteInt64BigEndian(bytes, milliseconds << 16);
        BinaryPrimitives.WriteUInt16BigEndian(bytes[6..], (ushort)(0x7000 | counter)); // version 7, then the counter
        RandomNumberGenerator.Fill(bytes[8..]);
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F)); // RFC 9562 variant
        return new Guid(bytes, bigEndian: true);
    }
}
