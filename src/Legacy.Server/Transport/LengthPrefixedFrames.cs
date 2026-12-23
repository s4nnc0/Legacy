using System.Buffers.Binary;

namespace Legacy.Server.Transport;

public delegate void FrameConsumer(ReadOnlySpan<byte> payload);

public static class LengthPrefixedFrames
{
    public const int HeaderLength = sizeof(ushort);

    public static byte[] Encode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(payload));
        var frame = new byte[HeaderLength + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)payload.Length));
        payload.CopyTo(frame.AsSpan(HeaderLength));
        return frame;
    }

    public static void ParseComplete(
        ReadOnlySpan<byte> aggregate,
        FrameConsumer consume,
        int maximumPayload = ushort.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(consume);
        if (aggregate.IsEmpty)
            throw new InvalidDataException("A decrypted aggregate cannot be empty.");
        if (maximumPayload is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maximumPayload));

        var offset = 0;
        while (offset < aggregate.Length)
        {
            if (aggregate.Length - offset < HeaderLength)
                throw new InvalidDataException("An inner frame has a truncated length prefix.");
            var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(aggregate[offset..]);
            if (payloadLength is 0 || payloadLength > maximumPayload)
                throw new InvalidDataException($"Inner frame payload {payloadLength} is invalid.");
            offset += HeaderLength;
            if (aggregate.Length - offset < payloadLength)
                throw new InvalidDataException("An inner frame has a truncated payload.");
            consume(aggregate.Slice(offset, payloadLength));
            offset += payloadLength;
        }
    }
}

public sealed class FrameDecoder
{
    private readonly int _maximumPayload;
    private readonly int _maximumAppend;
    private byte[] _buffer;
    private int _count;

    public FrameDecoder(int maximumPayload = ushort.MaxValue, int maximumAppend = 16 * 1024)
    {
        if (maximumPayload is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maximumPayload));
        if (maximumAppend <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumAppend));
        _maximumPayload = maximumPayload;
        _maximumAppend = maximumAppend;
        _buffer = new byte[Math.Min(maximumPayload + LengthPrefixedFrames.HeaderLength, 4096)];
    }

    public void Push(ReadOnlySpan<byte> data, FrameConsumer consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        if (data.Length > _maximumAppend)
            throw new InvalidDataException("A single transport read exceeded its configured bound.");
        EnsureCapacity(checked(_count + data.Length));
        data.CopyTo(_buffer.AsSpan(_count));
        _count += data.Length;

        var consumed = 0;
        while (_count - consumed >= LengthPrefixedFrames.HeaderLength)
        {
            var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(_buffer.AsSpan(consumed));
            if (payloadLength > _maximumPayload)
                throw new InvalidDataException($"Frame payload {payloadLength} exceeds {_maximumPayload} bytes.");
            var frameLength = LengthPrefixedFrames.HeaderLength + payloadLength;
            if (_count - consumed < frameLength)
                break;
            consume(_buffer.AsSpan(consumed + LengthPrefixedFrames.HeaderLength, payloadLength));
            consumed += frameLength;
        }

        if (consumed == 0)
            return;
        _buffer.AsSpan(consumed, _count - consumed).CopyTo(_buffer);
        _count -= consumed;
    }

    private void EnsureCapacity(int required)
    {
        var maximumBuffered = _maximumPayload + LengthPrefixedFrames.HeaderLength + _maximumAppend;
        if (required > maximumBuffered)
            throw new InvalidDataException("Buffered transport data exceeded its configured bound.");
        if (required <= _buffer.Length)
            return;
        var capacity = Math.Min(maximumBuffered, Math.Max(required, _buffer.Length * 2));
        Array.Resize(ref _buffer, capacity);
    }
}
