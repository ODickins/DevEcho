using System.Globalization;
using System.Text;

namespace DevEcho.Server.Traffic;

/// <summary>Something on the wire wasn't HTTP we can follow (a malformed head, a connection cut mid-message).</summary>
public sealed class HttpWireException(string message) : IOException(message);

/// <summary>
/// Buffered reading from a connection: lines for HTTP heads, then raw bytes for bodies. Bytes read ahead of a head
/// stay in the buffer and are handed out first, so nothing is lost when a body or a TLS handshake follows.
/// </summary>
public sealed class WireReader(Stream stream)
{
    private readonly byte[] _buffer = new byte[32 * 1024];
    private int _start;
    private int _end;

    public Stream Stream => stream;

    /// <summary>A line without its CRLF, or null when the connection closed before the line began.</summary>
    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var scanned = 0;
        while (true)
        {
            var index = Array.IndexOf(_buffer, (byte)'\n', _start + scanned, _end - _start - scanned);
            if (index >= 0)
            {
                var length = index - _start;
                if (length > 0 && _buffer[index - 1] == (byte)'\r')
                {
                    length--;
                }

                var line = Encoding.Latin1.GetString(_buffer, _start, length);
                _start = index + 1;
                return line;
            }

            scanned = _end - _start;
            if (!await FillAsync(cancellationToken))
            {
                if (_end == _start)
                {
                    return null;
                }

                throw new HttpWireException("The connection closed in the middle of a line.");
            }
        }
    }

    /// <summary>The next byte without consuming it, or -1 when the connection closed.</summary>
    public async ValueTask<int> PeekAsync(CancellationToken cancellationToken)
    {
        if (_end == _start && !await FillAsync(cancellationToken))
        {
            return -1;
        }

        return _buffer[_start];
    }

    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken)
    {
        if (_end > _start)
        {
            var count = Math.Min(destination.Length, _end - _start);
            _buffer.AsMemory(_start, count).CopyTo(destination);
            _start += count;
            return count;
        }

        return await stream.ReadAsync(destination, cancellationToken);
    }

    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_start == _end)
        {
            _start = _end = 0;
        }
        else if (_end == _buffer.Length)
        {
            if (_start == 0)
            {
                throw new HttpWireException($"A header line is longer than {_buffer.Length / 1024} KB.");
            }

            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        var read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
        _end += read;
        return read > 0;
    }
}

/// <summary>A stream that reads through a <see cref="WireReader"/> (its buffered bytes first) and writes straight through.</summary>
public sealed class WireStream(WireReader reader) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) =>
        reader.ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        reader.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        reader.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => reader.Stream.Write(buffer, offset, count);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        reader.Stream.WriteAsync(buffer, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        reader.Stream.WriteAsync(buffer, offset, count, cancellationToken);

    public override void Flush() => reader.Stream.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => reader.Stream.FlushAsync(cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>An HTTP/1.x request or response head: the start line and its headers, in order, duplicates kept.</summary>
public sealed class HttpHead
{
    private const int MaxHeaders = 256;

    /// <summary>Most bytes a whole head (start line and headers) may take: 96 KB, plenty for big cookies.</summary>
    public const int MaxHeadBytes = 96 * 1024;

    public required string StartLine { get; set; }

    public List<KeyValuePair<string, string>> Headers { get; } = [];

    /// <summary>The first value of a header, or null.</summary>
    public string? Get(string name)
    {
        foreach (var header in Headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }

    /// <summary>True when a comma-separated header (Connection, Transfer-Encoding, Upgrade) holds the token.</summary>
    public bool HasToken(string name, string token) =>
        Headers.Any(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)
            && h.Value.Split(',').Any(v => string.Equals(v.Trim(), token, StringComparison.OrdinalIgnoreCase)));

    public void Remove(string name) => Headers.RemoveAll(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase));

    public byte[] Serialize()
    {
        var builder = new StringBuilder(StartLine.Length + Headers.Count * 40);
        builder.Append(StartLine).Append("\r\n");
        foreach (var header in Headers)
        {
            builder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }

        builder.Append("\r\n");
        return Encoding.Latin1.GetBytes(builder.ToString());
    }

    /// <summary>Reads a head. Null when the connection closed cleanly before one began.</summary>
    public static async Task<HttpHead?> ReadAsync(WireReader reader, CancellationToken cancellationToken)
    {
        string? line;
        do
        {
            // Some clients send a stray CRLF after a body; skip blank lines before the start line.
            line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return null;
            }
        }
        while (line.Length == 0);

        CheckLine(line);
        var head = new HttpHead { StartLine = line };
        var total = line.Length;
        while (true)
        {
            line = await reader.ReadLineAsync(cancellationToken)
                ?? throw new HttpWireException("The connection closed in the middle of the headers.");
            if (line.Length == 0)
            {
                return head;
            }

            CheckLine(line);
            total += line.Length + 2;
            if (total > MaxHeadBytes)
            {
                throw new HttpWireException($"The headers are larger than {MaxHeadBytes / 1024} KB.");
            }

            if (head.Headers.Count >= MaxHeaders)
            {
                throw new HttpWireException($"More than {MaxHeaders} headers.");
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                if (line[0] is ' ' or '\t' && head.Headers.Count > 0)
                {
                    // Obsolete folded header: join it to the previous one.
                    var last = head.Headers[^1];
                    head.Headers[^1] = new(last.Key, last.Value + " " + line.Trim());
                    continue;
                }

                throw new HttpWireException($"Malformed header line: {line}");
            }

            head.Headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }
    }

    /// <summary>A CR on its own inside a line means another parser could split it differently (RFC 9112 §2.2), so refuse it.</summary>
    private static void CheckLine(string line)
    {
        if (line.Contains('\r') || line.Contains('\0'))
        {
            throw new HttpWireException("A header line holds a bare CR or NUL character.");
        }
    }

    /// <summary>Splits "GET /path HTTP/1.1" (or "HTTP/1.1 200 OK") into its three parts.</summary>
    public (string First, string Second, string Third) Parts()
    {
        var first = StartLine.IndexOf(' ');
        if (first < 0)
        {
            throw new HttpWireException($"Malformed start line: {StartLine}");
        }

        var second = StartLine.IndexOf(' ', first + 1);
        return second < 0
            ? (StartLine[..first], StartLine[(first + 1)..], string.Empty)
            : (StartLine[..first], StartLine[(first + 1)..second], StartLine[(second + 1)..]);
    }

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(Headers.Select(h => new HeaderPair(h.Key, h.Value)));

    public sealed record HeaderPair(string Name, string Value);
}

public enum BodyFraming
{
    None,
    Length,
    Chunked,
    UntilClose,
}

/// <summary>Keeps the first bytes of a body (up to a cap) and counts all of them.</summary>
public sealed class BodyCapture(int limit)
{
    private readonly MemoryStream _kept = new();

    public long Total { get; private set; }

    public bool Truncated => Total > _kept.Length;

    public void Add(ReadOnlySpan<byte> data)
    {
        Total += data.Length;
        var room = limit - (int)_kept.Length;
        if (room > 0)
        {
            _kept.Write(data[..Math.Min(room, data.Length)]);
        }
    }

    public byte[]? ToArray() => Total == 0 ? null : _kept.ToArray();
}

/// <summary>Reads HTTP/1.1 bodies off one connection and writes them to another, unchanged, while recording them.</summary>
public static class HttpBody
{
    /// <summary>
    /// How a request body is framed (RFC 9112 §6). Chunked wins over Content-Length, and the caller must drop
    /// Content-Length before passing the request on; any other Transfer-Encoding, or Content-Length values that
    /// disagree, can't be framed safely and are refused.
    /// </summary>
    public static BodyFraming RequestFraming(HttpHead head, out long length)
    {
        length = 0;
        if (head.Get("Transfer-Encoding") is not null)
        {
            var codings = head.Headers
                .Where(h => string.Equals(h.Key, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                .SelectMany(h => h.Value.Split(','))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .ToList();
            if (codings.Count == 0 || !string.Equals(codings[^1], "chunked", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpWireException("A request's Transfer-Encoding must end with chunked.");
            }

            return BodyFraming.Chunked;
        }

        return ContentLength(head, out length) && length > 0 ? BodyFraming.Length : BodyFraming.None;
    }

    public static BodyFraming ResponseFraming(HttpHead head, string requestMethod, int status, out long length)
    {
        length = 0;
        if (string.Equals(requestMethod, "HEAD", StringComparison.OrdinalIgnoreCase) || status is < 200 or 204 or 304)
        {
            return BodyFraming.None;
        }

        if (head.HasToken("Transfer-Encoding", "chunked"))
        {
            return BodyFraming.Chunked;
        }

        if (ContentLength(head, out length))
        {
            return length > 0 ? BodyFraming.Length : BodyFraming.None;
        }

        return BodyFraming.UntilClose;
    }

    /// <summary>The Content-Length. Repeated values (headers or a comma list) must all agree, or the message is refused.</summary>
    private static bool ContentLength(HttpHead head, out long length)
    {
        length = 0;
        var values = head.Headers
            .Where(h => string.Equals(h.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            .SelectMany(h => h.Value.Split(','))
            .Select(v => v.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (values.Count == 0)
        {
            return false;
        }

        if (values.Count > 1 || !long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out length))
        {
            throw new HttpWireException($"Content-Length '{string.Join(", ", values)}' isn't one whole number.");
        }

        return true;
    }

    /// <summary>
    /// Copies a body. Chunked bodies are passed on with their chunk framing as sent, and recorded without it.
    /// Each piece is flushed straight away, so streams (server-sent events, slow downloads) reach the app as they arrive.
    /// </summary>
    public static async Task CopyAsync(
        WireReader source, Stream destination, BodyFraming framing, long length, BodyCapture capture,
        Action<ReadOnlyMemory<byte>>? tap, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        switch (framing)
        {
            case BodyFraming.None:
                return;

            case BodyFraming.Length:
                await CopyExactlyAsync(source, destination, length, buffer, capture, tap, cancellationToken);
                return;

            case BodyFraming.UntilClose:
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                    {
                        return;
                    }

                    capture.Add(buffer.AsSpan(0, read));
                    tap?.Invoke(buffer.AsMemory(0, read));
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    await destination.FlushAsync(cancellationToken);
                }

            case BodyFraming.Chunked:
                while (true)
                {
                    var sizeLine = await source.ReadLineAsync(cancellationToken)
                        ?? throw new HttpWireException("The connection closed in the middle of a chunked body.");
                    await WriteLineAsync(destination, sizeLine, cancellationToken);
                    var hex = sizeLine.Split(';')[0].Trim();
                    if (!long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size) || size < 0)
                    {
                        throw new HttpWireException($"Malformed chunk size: {sizeLine}");
                    }

                    if (size == 0)
                    {
                        // Trailers, then the blank line that ends the body.
                        while (true)
                        {
                            var trailer = await source.ReadLineAsync(cancellationToken) ?? string.Empty;
                            await WriteLineAsync(destination, trailer, cancellationToken);
                            if (trailer.Length == 0)
                            {
                                await destination.FlushAsync(cancellationToken);
                                return;
                            }
                        }
                    }

                    await CopyExactlyAsync(source, destination, size, buffer, capture, tap, cancellationToken);
                    var end = await source.ReadLineAsync(cancellationToken)
                        ?? throw new HttpWireException("The connection closed in the middle of a chunked body.");
                    if (end.Length != 0)
                    {
                        throw new HttpWireException("A chunk wasn't followed by a line break.");
                    }

                    await WriteLineAsync(destination, end, cancellationToken);
                    await destination.FlushAsync(cancellationToken);
                }
        }
    }

    private static async Task CopyExactlyAsync(
        WireReader source, Stream destination, long length, byte[] buffer, BodyCapture capture,
        Action<ReadOnlyMemory<byte>>? tap, CancellationToken cancellationToken)
    {
        var remaining = length;
        while (remaining > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
            if (read == 0)
            {
                throw new HttpWireException($"The connection closed with {remaining} bytes of the body still to come.");
            }

            capture.Add(buffer.AsSpan(0, read));
            tap?.Invoke(buffer.AsMemory(0, read));
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            remaining -= read;
        }

        await destination.FlushAsync(cancellationToken);
    }

    private static ValueTask WriteLineAsync(Stream destination, string line, CancellationToken cancellationToken) =>
        destination.WriteAsync(Encoding.Latin1.GetBytes(line + "\r\n"), cancellationToken);
}
