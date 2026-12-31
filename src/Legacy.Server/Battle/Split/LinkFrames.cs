using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Legacy.Server.Battle.Split;

/// <summary>A frame as read: its type, its sequence number and the UTF-8 JSON after the header.</summary>
internal readonly record struct LinkFrame(LinkType Type, ulong Seq, ReadOnlyMemory<byte> Json)
{
    public int Length => LinkFrames.MinimumLength + Json.Length;
}

/// <summary>A frame that breaks the format: it closes the link, never the process.</summary>
internal sealed class LinkFrameException(string reason) : IOException($"link frame: {reason}")
{
    public string Reason { get; } = reason;
}

/// <summary>
/// The frame of the link: u32 big-endian length (type + sequence + JSON), u8 <see cref="LinkType"/>, u64 big-endian sequence number, UTF-8
/// JSON.
/// </summary>
internal static class LinkFrames
{
    public const int PrefixLength = 4;
    public const int HeaderLength = 13;
    public const int MinimumLength = 9;
    public const int MaximumLength = 1 << 20;

    /// <summary>The largest Challenge the town reads before the Battle process has proved the key.</summary>
    public const int HandshakeLimit = 4096;

    /// <summary>
    /// The largest Hello the Battle process reads from a peer that has not proved the key, into a buffer of this fixed size.
    /// </summary>
    public const int HelloLimit = 16 * 1024;

    /// <summary>
    /// The largest Welcome the town reads before it checks the MAC, into a buffer of this fixed size made once: it lists every live match
    /// and Campaign battle (about 130 B each).
    /// </summary>
    public const int WelcomeLimit = MaximumLength;

    /// <summary>The wait for every frame of the handshake, from the moment the previous step ended.</summary>
    public static readonly TimeSpan HandshakeDeadline = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The town's wait for the Welcome after its Hello: the Battle process may wait 2 s for the reader and 2 s for the writer of the link
    /// it replaces before it answers.
    /// </summary>
    public static readonly TimeSpan WelcomeDeadline = TimeSpan.FromSeconds(6);

    public static byte[] Encode<T>(LinkType type, T message, JsonTypeInfo<T> info) =>
        Encode(type, JsonSerializer.SerializeToUtf8Bytes(message, info));

    public static byte[] Encode(LinkType type, ReadOnlySpan<byte> json)
    {
        var length = MinimumLength + json.Length;
        if (length > MaximumLength)
            throw new ArgumentOutOfRangeException(nameof(json), $"a {LinkLines.Name(type)} of {length} B is above {MaximumLength} B");
        var frame = new byte[PrefixLength + length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)length);
        frame[PrefixLength] = (byte)type;
        json.CopyTo(frame.AsSpan(HeaderLength));
        return frame;
    }

    /// <summary>Writes the sequence number into an encoded frame (the writer numbers frames in the order it sends them).</summary>
    public static void Stamp(byte[] frame, ulong seq) => BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(PrefixLength + 1), seq);

    public static LinkType TypeOf(byte[] frame) => (LinkType)frame[PrefixLength];

    /// <summary>One frame of an authenticated link; the socket's receive timeout bounds every wait.</summary>
    public static LinkFrame Read(Stream stream, int limit = MaximumLength)
    {
        Span<byte> prefix = stackalloc byte[PrefixLength];
        stream.ReadExactly(prefix);
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length < MinimumLength || length > limit)
            throw new LinkFrameException($"length {length} outside {MinimumLength}..{limit}");
        var body = new byte[length];
        stream.ReadExactly(body);
        return new LinkFrame((LinkType)body[0], BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(1)),
            body.AsMemory(MinimumLength));
    }

    public static LinkFrame ReadBounded(Socket socket, byte[] buffer, long deadline)
    {
        ReceiveExactly(socket, buffer.AsSpan(0, PrefixLength), deadline);
        var length = BinaryPrimitives.ReadUInt32BigEndian(buffer);
        if (length < MinimumLength || length > buffer.Length - PrefixLength)
            throw new LinkFrameException($"handshake length {length} outside {MinimumLength}..{buffer.Length - PrefixLength}");
        ReceiveExactly(socket, buffer.AsSpan(PrefixLength, (int)length), deadline);
        return new LinkFrame((LinkType)buffer[PrefixLength],
            BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(PrefixLength + 1)),
            buffer.AsMemory(HeaderLength, (int)length - MinimumLength));
    }

    /// <summary>Sends a whole frame on a blocking socket within its send timeout.</summary>
    public static void Send(Socket socket, byte[] frame)
    {
        var sent = 0;
        while (sent < frame.Length)
            sent += socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
    }

    private static void ReceiveExactly(Socket socket, Span<byte> target, long deadline)
    {
        var read = 0;
        while (read < target.Length)
        {
            var left = deadline - Environment.TickCount64;
            if (left <= 0)
                throw new LinkFrameException("handshake deadline passed");
            socket.ReceiveTimeout = (int)Math.Min(left, int.MaxValue);
            var count = socket.Receive(target[read..]);
            if (count == 0)
                throw new EndOfStreamException("the peer closed the link");
            read += count;
        }
    }

    public static T Parse<T>(LinkFrame frame, JsonTypeInfo<T> info) where T : class =>
        JsonSerializer.Deserialize(frame.Json.Span, info) ?? throw new LinkFrameException($"{LinkLines.Name(frame.Type)} is null");
}
