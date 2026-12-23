using System.Collections;
using System.Diagnostics;
using System.Numerics;

namespace Legacy.Server.Battle;

public sealed class StampedPackets(IReadOnlyList<byte[]> packets, long queuedAt, LagWire wire) : IReadOnlyList<byte[]>
{
    public long QueuedAt { get; } = queuedAt;
    public LagWire Wire { get; } = wire;
    public byte[] this[int index] => packets[index];
    public int Count => packets.Count;
    public IEnumerator<byte[]> GetEnumerator() => packets.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class LagWire
{
    private int _depth;
    private int _depthMax;
    private readonly int[] _write = new int[LagLedgerPackets.Log2Buckets];

    public int Depth => Volatile.Read(ref _depth);

    public void Queued()
    {
        var depth = Interlocked.Increment(ref _depth);
        int seen;
        while ((seen = Volatile.Read(ref _depthMax)) < depth && Interlocked.CompareExchange(ref _depthMax, depth, seen) != seen)
        {
        }
    }

    public void NotQueued() => Interlocked.Decrement(ref _depth);

    public void Written(long micros)
    {
        Interlocked.Decrement(ref _depth);
        Interlocked.Increment(ref _write[LagLedgerPackets.Log2Bucket(micros)]);
    }

    /// <summary>The maximum since the last take; the next window starts at the depth now.</summary>
    public int TakeDepthMax() => Interlocked.Exchange(ref _depthMax, Volatile.Read(ref _depth));

    /// <summary>The write buckets since the last take, cleared.</summary>
    public int TakeWrites(int[] into)
    {
        var samples = 0;
        for (var index = 0; index < _write.Length; index++)
            samples += into[index] = Interlocked.Exchange(ref _write[index], 0);
        return samples;
    }
}

public static class LagLedgerPackets
{
    public const int Log2Buckets = 24;

    private static readonly double MicrosPerTick = 1_000_000.0 / Stopwatch.Frequency;

    public static long StopwatchMicros() => (long)(Stopwatch.GetTimestamp() * MicrosPerTick);

    /// <summary>The time source of the ledger in µs.</summary>
    internal static Func<long> Micros { get; set; } = StopwatchMicros;

    /// <summary>0 for under 1 µs, else b for 2^(b−1)..</summary>
    public static int Log2Bucket(long micros) =>
        micros <= 0 ? 0 : Math.Min(Log2Buckets - 1, 64 - BitOperations.LeadingZeroCount((ulong)micros));

    /// <summary>A batch goes to the connection's channel stamped; false when the channel did not take it.</summary>
    public static bool Send(long connection, IReadOnlyList<byte[]> packets, LagWire wire)
    {
        var stamped = new StampedPackets(packets, Micros(), wire);
        wire.Queued();
        if (ArenaBattleChannel.TrySend(connection, stamped))
            return true;
        wire.NotQueued();
        return false;
    }

    /// <summary>The writer sent a batch: a stamped one counts its queue time; any other batch is not counted.</summary>
    public static void Written(IReadOnlyList<byte[]> packets)
    {
        if (packets is StampedPackets stamped)
            stamped.Wire.Written(Micros() - stamped.QueuedAt);
    }
}
