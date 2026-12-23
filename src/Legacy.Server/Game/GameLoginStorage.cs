using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Transport;

namespace Legacy.Server.Game;

public static class GameLoginStorage
{
    /// <summary>The longest a packet waits from its arrival.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(40);

    /// <summary>How often a waiting packet looks at the storage again.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    /// <summary>Connections that wait at once; the next one runs its handler at once, as under close.</summary>
    public const int WaiterLimit = 2000;

    /// <summary>Waiting packets let go to their handlers within one poll once the storage answers again.</summary>
    public const int ReleasePerPoll = 50;

    /// <summary>Lines a second over all connections; the rest are counted and named in the next line.</summary>
    internal const int LinesPerSecond = 20;

    private static readonly object LineGate = new();
    private static volatile bool _wait;
    private static GameLoginStorageTestingRule _rule = GameLoginStorageTestingRule.Close;
    private static IGameRepository? _storage;
    private static int _waiters;
    private static int _probing;
    private static long _reads;
    private static long _probeDue;
    private static long _release;
    private static long _downAt;
    private static long _upAt;
    private static long _waited;
    private static long _resumed;
    private static long _expired;
    private static long _overLimit;
    private static long _maxWaitMs;
    private static long _lineSecond = long.MinValue;
    private static int _lines;
    private static int _unwritten;

    public static GameLoginStorageTestingRule Rule => _rule;

    /// <summary>The first test of the hook: false under close.</summary>
    public static bool Wait => _wait;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeSpan DeadlineInForce { get; set; } = Deadline;

    internal static TimeSpan PollInForce { get; set; } = Poll;

    internal static int LimitInForce { get; set; } = WaiterLimit;

    internal static int ReleaseInForce { get; set; } = ReleasePerPoll;

    /// <summary>The storage read before a scene change (<see cref="UseStorage"/>).</summary>
    internal static IGameRepository? Storage => Volatile.Read(ref _storage);

    /// <summary>Packets that waited since the start.</summary>
    internal static long Waited => Interlocked.Read(ref _waited);

    /// <summary>Waiting packets whose deadline ran out (their handler ran as under close).</summary>
    internal static long Expired => Interlocked.Read(ref _expired);

    public static void Use(GameLoginStorageTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.gameLoginStorage must be close or wait; the configuration gives {rule:D}.");
        _rule = rule;
        _wait = rule == GameLoginStorageTestingRule.Wait;
    }

    /// <summary>
    /// At the start, with the persistence rule: wait needs failFast, whose 3 s limits and breaker end a read of a database that stopped
    /// answering within 9 s.
    /// </summary>
    public static void Use(GameLoginStorageTestingRule rule, PersistenceTestingRule persistence)
    {
        // The Battle process takes no Game login and reads no storage (its persistence is the link), so the rule has nothing to wait on
        // there.
        if (!Battle.Split.BattleRoleOps.Active && rule == GameLoginStorageTestingRule.Wait &&
            (persistence & PersistenceTestingRule.FailFast) == PersistenceTestingRule.None)
            throw new InvalidDataException("testing.gameLoginStorage wait needs testing.persistence failFast: without its 3 s " +
                "limits and breaker a storage read can outlast the client's 50 s latch.");
        Use(rule);
    }

    /// <summary>The town's storage, read before a scene change under wait; null (the Battle process) reads nothing.</summary>
    public static void UseStorage(IGameRepository? storage) => Volatile.Write(ref _storage, storage);

    /// <summary>A packet the rule holds: one of the scene changes.</summary>
    public static bool Takes(GameSessionContext session, byte[] packet) =>
        packet.Length >= 2 && PacketFaults.IsSceneChange(BinaryPrimitives.ReadUInt16BigEndian(packet));

    /// <summary>Under wait, in place of the read loop's <c>sendGate.WaitAsync</c>.</summary>
    public static async Task EnterAsync(GameSessionContext session, byte[] packet, SemaphoreSlim sendGate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(sendGate);
        var arrived = Clock();
        string? error = null;
        // While other packets wait and no read succeeded since the last failure, this one joins them without a read.
        if (!KnownDown() && Check(session, packet, out error))
        {
            await sendGate.WaitAsync(cancellationToken);
            return;
        }
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (Interlocked.Increment(ref _waiters) > LimitInForce)
        {
            var waiting = Interlocked.Decrement(ref _waiters);
            Interlocked.Increment(ref _overLimit);
            Line($"Game[{session.ConnectionId}] 0x{opcode:X4} not held for the storage: {waiting} connections wait already; " +
                "its handler runs now, as under close (gameLoginStorage)");
            await sendGate.WaitAsync(cancellationToken);
            return;
        }
        Interlocked.Increment(ref _waited);
        // The reads up to this packet's failure (or to its joining a known failure): a good read numbered above it, by whichever packet
        // made it, lets this one go without a read of its own.
        var mark = Interlocked.Read(ref _reads);
        var deadline = (long)DeadlineInForce.TotalMilliseconds;
        var resumed = false;
        try
        {
            Line($"Game[{session.ConnectionId}] 0x{opcode:X4} waits for the storage" + (error is null ? "" : $" ({error})") +
                $", at most {DeadlineInForce.TotalSeconds:0.#} s (gameLoginStorage)");
            while (true)
            {
                await Task.Delay(PollInForce, cancellationToken);
                if (Clock() - arrived >= deadline)
                    break;
                if (Interlocked.Read(ref _upAt) > mark)
                {
                    if (TakeRelease())
                    {
                        resumed = true;
                        break;
                    }
                    continue;
                }
                // One read a poll for all waiting packets, one at a time; the others look again at the next poll.
                if (!TakeProbe())
                    continue;
                bool good;
                try
                {
                    good = Interlocked.Read(ref _upAt) > mark || Check(session, packet, out _);
                }
                finally
                {
                    Volatile.Write(ref _probing, 0);
                }
                if (good)
                {
                    if (TakeRelease())
                    {
                        resumed = true;
                        break;
                    }
                    continue;
                }
                if (Clock() - arrived >= deadline)
                    break;
            }
        }
        finally
        {
            Interlocked.Decrement(ref _waiters);
        }
        var waited = Math.Max(0, Clock() - arrived);
        long seen;
        while (waited > (seen = Interlocked.Read(ref _maxWaitMs)) &&
               Interlocked.CompareExchange(ref _maxWaitMs, waited, seen) != seen)
        {
        }
        if (resumed)
        {
            Interlocked.Increment(ref _resumed);
            Line($"Game[{session.ConnectionId}] 0x{opcode:X4} waited {waited / 1000.0:0.0} s for the storage; handled now (gameLoginStorage)");
        }
        else
        {
            Interlocked.Increment(ref _expired);
            Line($"Game[{session.ConnectionId}] 0x{opcode:X4} waited {waited / 1000.0:0.0} s for the storage, the deadline; its handler " +
                "runs now, as under close (gameLoginStorage)");
        }
        await sendGate.WaitAsync(cancellationToken);
    }

    /// <summary>The right to read for all waiting packets.</summary>
    private static bool TakeProbe()
    {
        var now = Clock();
        var due = Interlocked.Read(ref _probeDue);
        if (now < due || Interlocked.CompareExchange(ref _probing, 1, 0) != 0)
            return false;
        if (Interlocked.CompareExchange(ref _probeDue, now + (long)PollInForce.TotalMilliseconds, due) == due)
            return true;
        Volatile.Write(ref _probing, 0);
        return false;
    }

    /// <summary>One of the <see cref="ReleaseInForce"/> places of the current poll (the poll's number in the high bits).</summary>
    private static bool TakeRelease()
    {
        var window = Clock() / Math.Max(1L, (long)PollInForce.TotalMilliseconds);
        while (true)
        {
            var seen = Interlocked.Read(ref _release);
            var count = seen >> 24 == window ? seen & 0xFF_FFFF : 0;
            if (count >= ReleaseInForce)
                return false;
            if (Interlocked.CompareExchange(ref _release, (window << 24) | (count + 1), seen) == seen)
                return true;
        }
    }

    /// <summary>Some packets wait and the last read failed: a new one need not read again.</summary>
    private static bool KnownDown() =>
        Volatile.Read(ref _waiters) > 0 && Interlocked.Read(ref _downAt) > Interlocked.Read(ref _upAt);

    /// <summary>
    /// One read of the character through the same storage (and breaker) the handlers use; false on a storage failure
    /// (<see cref="PacketFaults.IsStorage"/>).
    /// </summary>
    private static bool Check(GameSessionContext session, byte[] packet, out string? error)
    {
        error = null;
        var storage = Volatile.Read(ref _storage);
        if (storage is null)
            return true;
        var character = BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.Login && packet.Length >= 10
            ? BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(6))
            : session.CharacterId;
        try
        {
            storage.IsCharacterOwnedBy(0, Math.Max(0, character));
        }
        catch (Exception exception) when (PacketFaults.IsStorage(exception))
        {
            Interlocked.Exchange(ref _downAt, Interlocked.Increment(ref _reads));
            error = $"{exception.GetType().Name}: {exception.Message}";
            return false;
        }
        catch (Exception)
        {
            return true;
        }
        Interlocked.Exchange(ref _upAt, Interlocked.Increment(ref _reads));
        return true;
    }

    private static void Line(string text)
    {
        var second = Clock() / 1000;
        int unwritten;
        lock (LineGate)
        {
            if (second != _lineSecond)
            {
                _lineSecond = second;
                _lines = 0;
            }
            if (++_lines > LinesPerSecond)
            {
                _unwritten++;
                return;
            }
            unwritten = _unwritten;
            _unwritten = 0;
        }
        ConsoleLog.Warning(unwritten == 0 ? text : $"{text}; {unwritten} more lines of gameLoginStorage left out before this one");
    }
}
