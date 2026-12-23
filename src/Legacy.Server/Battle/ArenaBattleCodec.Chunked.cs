namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    private static volatile bool _chunkedRaw;

    /// <summary>The relay encoding of every match (set with the NPC authority block).</summary>
    public static void UseChunkedRaw(bool chunked) => _chunkedRaw = chunked;

    public static bool ChunkedRaw => _chunkedRaw;

    /// <summary>At most this many source bits in one field.</summary>
    public const int RawChunkBits = 32;

    /// <summary>Source bits offset.. offset + count − 1 (count 1..32) as a value whose bit i is source bit offset + i.</summary>
    internal static uint ReadChunk(ReadOnlySpan<byte> source, int offset, int count)
    {
        var first = offset >> 3;
        var last = (offset + count - 1) >> 3;
        ulong window = 0;
        for (var index = first; index <= last; index++)
            window |= (ulong)source[index] << ((index - first) * 8);
        window >>= offset & 7;
        return count == RawChunkBits ? (uint)window : (uint)(window & ((1UL << count) - 1));
    }

    public sealed partial class Events
    {
        private Events AddRawChunked(uint id, byte role, ReadOnlySpan<byte> source, int bitOffset, int bitCount)
        {
            if (id >= 1u << 7 || role >= 1 << 7)
                throw new ArgumentOutOfRangeException(nameof(id));
            _fields.EnsureCapacity(_fields.Count + 2 + (bitCount + RawChunkBits - 1) / RawChunkBits);
            _fields.Add((id, 7));
            _fields.Add((role, 7));
            for (var done = 0; done < bitCount; done += RawChunkBits)
            {
                var bits = Math.Min(RawChunkBits, bitCount - done);
                _fields.Add((ReadChunk(source, bitOffset + done, bits), bits));
            }
            Count++;
            return this;
        }
    }
}
