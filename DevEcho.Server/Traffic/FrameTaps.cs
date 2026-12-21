using System.Text;

namespace DevEcho.Server.Traffic;

/// <summary>A frame seen on the wire, handed to the recorder.</summary>
public readonly record struct TappedFrame(string Type, byte[] Payload, int Size, bool Truncated);

/// <summary>
/// Follows WebSocket frames (RFC 6455) in one direction of a connection as the bytes go past, without changing them.
/// Client frames are masked; we unmask our copy. Compression is never negotiated while we record (we drop
/// Sec-WebSocket-Extensions from the upgrade request), so payloads are readable as sent.
/// </summary>
public sealed class WebSocketTap(int maxPayload, Action<TappedFrame> onFrame)
{
    private readonly byte[] _head = new byte[14];
    private int _headLength;
    private int _headNeeded = 2;
    private bool _inPayload;
    private long _remaining;
    private long _size;
    private int _opcode;
    private bool _masked;
    private int _maskIndex;
    private MemoryStream _payload = new();

    public void Feed(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            if (!_inPayload)
            {
                var take = Math.Min(_headNeeded - _headLength, data.Length);
                data[..take].CopyTo(_head.AsSpan(_headLength));
                _headLength += take;
                data = data[take..];
                if (_headLength < _headNeeded)
                {
                    continue;
                }

                if (_headLength == 2)
                {
                    var length7 = _head[1] & 0x7F;
                    _masked = (_head[1] & 0x80) != 0;
                    _headNeeded = 2 + (length7 == 126 ? 2 : length7 == 127 ? 8 : 0) + (_masked ? 4 : 0);
                    if (_headLength < _headNeeded)
                    {
                        continue;
                    }
                }

                StartPayload();
                continue;
            }

            var count = (int)Math.Min(_remaining, data.Length);
            var room = maxPayload - (int)_payload.Length;
            if (room > 0)
            {
                var keep = data[..Math.Min(room, count)];
                if (_masked)
                {
                    var unmasked = keep.ToArray();
                    var maskOffset = _headNeeded - 4;
                    for (var i = 0; i < unmasked.Length; i++)
                    {
                        unmasked[i] ^= _head[maskOffset + ((_maskIndex + i) & 3)];
                    }

                    _payload.Write(unmasked);
                }
                else
                {
                    _payload.Write(keep);
                }
            }

            _maskIndex += count;
            _remaining -= count;
            data = data[count..];
            if (_remaining == 0)
            {
                Emit();
            }
        }
    }

    private void StartPayload()
    {
        _opcode = _head[0] & 0x0F;
        var length7 = _head[1] & 0x7F;
        _size = length7 switch
        {
            126 => (_head[2] << 8) | _head[3],
            127 => (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(_head.AsSpan(2, 8)),
            _ => length7,
        };
        if (_size < 0)
        {
            // RFC 6455 says the top bit must be 0; a frame claiming more is broken, so stop reading this stream.
            throw new InvalidDataException("A WebSocket frame claimed a length over 2^63 bytes.");
        }

        _remaining = _size;
        _maskIndex = 0;
        _payload = new MemoryStream();
        _inPayload = true;
        if (_remaining == 0)
        {
            Emit();
        }
    }

    private void Emit()
    {
        var type = _opcode switch
        {
            0 => "continuation",
            1 => "text",
            2 => "binary",
            8 => "close",
            9 => "ping",
            10 => "pong",
            _ => "other",
        };
        var payload = _payload.ToArray();
        onFrame(new TappedFrame(type, payload, (int)Math.Min(_size, int.MaxValue), _size > payload.Length));
        _inPayload = false;
        _headLength = 0;
        _headNeeded = 2;
    }
}

/// <summary>Splits a text/event-stream response into its events (separated by a blank line) as they arrive.</summary>
public sealed class ServerSentEventTap(int maxPayload, Action<TappedFrame> onFrame)
{
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _pending = new();

    public void Feed(ReadOnlySpan<byte> data)
    {
        var chars = new char[Encoding.UTF8.GetMaxCharCount(data.Length)];
        var count = _decoder.GetChars(data, chars, flush: false);
        _pending.Append(chars, 0, count);
        _pending.Replace("\r\n", "\n");

        var text = _pending.ToString();
        var start = 0;
        int end;
        while ((end = text.IndexOf("\n\n", start, StringComparison.Ordinal)) >= 0)
        {
            Emit(text[start..end]);
            start = end + 2;
        }

        _pending.Clear().Append(text, start, text.Length - start);

        // A stream that never sends a blank line must not grow without end.
        if (_pending.Length > maxPayload * 4)
        {
            Emit(_pending.ToString());
            _pending.Clear();
        }
    }

    private void Emit(string block)
    {
        if (block.Trim().Length == 0)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(block);
        var kept = bytes.Length > maxPayload ? bytes[..maxPayload] : bytes;
        onFrame(new TappedFrame("event", kept, bytes.Length, kept.Length < bytes.Length));
    }
}
