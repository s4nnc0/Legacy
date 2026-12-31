using System.Buffers.Binary;
using System.Collections.Concurrent;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>One FIFO per Game connection for the pushes other players cause (<see cref="GamePushesTestingRule.Ordered"/>).</summary>
public static class GamePushQueue
{
    /// <summary>Queued pushes above which a body's new 680E replaces its older queued one.</summary>
    public const int DefaultSoftItems = 256;

    /// <summary>Queued pushes above which the connection is a slow consumer.</summary>
    public const int DefaultHardItems = 1024;

    /// <summary>Queued packet bytes above which the connection is a slow consumer.</summary>
    public const long DefaultHardBytes = 512 * 1024;

    /// <summary>No completed write for this long while a push waits makes the connection a slow consumer.</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(30);

    /// <summary>How often the stall and the closed connections are checked.</summary>
    public static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(5);

    /// <summary>How long a held queue waits for its 030A answer at most (sceneEntry: reconcile).</summary>
    public static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Every this many checks (once a minute) the check writes the counts of <see cref="Read"/> as one line, unless nothing has moved since
    /// the last line.
    /// </summary>
    public const int ReportEvery = 12;

    private const ushort Walk = 0x680E, Spawn = 0x680F, Removal = 0x6810;
    private const int TrimAbove = 64;

    private static readonly ConcurrentDictionary<long, ConnectionQueue> Queues = new();
    private static GamePushesTestingRule _rule = GamePushesTestingRule.TaskPerPush;
    private static Timer? _sweeper;
    private static Bounds _bounds = new(DefaultSoftItems, DefaultHardItems, DefaultHardBytes);
    private static Action<long, string>? _closer = Transport.GameConnectionLinks.Close;
    private static long _pushes, _written, _collapsed, _dropped, _failed, _condemned, _waves, _stale, _redundant;
    // The checks since the rule was turned on, and the counts of the last line (a boxed Counts).
    private static long _checks;
    private static object? _reported;

    /// <summary>
    /// Every push handed to a queue ends in one of Written, Collapsed, Dropped, Failed, Stale or Redundant, or is still queued or being
    /// written.
    /// </summary>
    public readonly record struct Counts(long Pushes, long Written, long Collapsed, long Dropped, long Failed,
        long Condemned, long Waves, int Connections, long Stale, long Redundant = 0);

    private sealed record Bounds(int SoftItems, int HardItems, long HardBytes);

    /// <summary>
    /// One push as it is queued: the packets of its frame, their bytes, whether it is one 680E, whether every packet is a body's 680F, 680E
    /// or 6810, and the bodies it carries.
    /// </summary>
    private sealed record Push(IReadOnlyList<byte[]> Packets, long Bytes, bool IsWalk, bool IsBody, int[] Entities);

    /// <summary>A push in one recipient's queue, with the scene the recipient was in when it was decided (0: any).</summary>
    private sealed class Item(Push push, int scene)
    {
        public Push Push = push;
        public int Scene = scene;
    }

    private enum Admission { Queued, Wave, Collapsed, Dropped, Condemned }

    private enum Check { Write, Stale, Redundant }

    public static GamePushesTestingRule Rule => _rule;

    private static volatile bool _contain;

    /// <summary>The warning lines of contained drain and check faults, across every connection.</summary>
    internal static readonly FaultLineBudget FaultLines = new(10, TimeSpan.FromSeconds(10));

    public static FaultContainmentTestingRule FaultRule => _contain ? FaultContainmentTestingRule.Contain : FaultContainmentTestingRule.Off;

    public static void UseFaults(FaultContainmentTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.faultContainment has an unknown value ({(int)rule}).");
        _contain = rule == FaultContainmentTestingRule.Contain;
    }

    /// <summary>A warning line within <see cref="FaultLines"/>; under contain a failing log write is counted, not thrown.</summary>
    private static void FaultWarning(string line)
    {
        if (FaultLines.Admit(line) is not { } admitted)
            return;
        try
        {
            ConsoleLog.Warning(admitted);
        }
        catch (Exception) when (_contain)
        {
            // Counted, and the line still goes out: GuardedLine tries the log once more, then the standard error.
            Interlocked.Increment(ref _logFailures);
            LastChance.GuardedLine(false, admitted);
        }
    }

    private static long _logFailures;

    /// <summary>True under <see cref="GamePushesTestingRule.Ordered"/>; false leaves the push to its own pool task.</summary>
    public static bool Active => _rule == GamePushesTestingRule.Ordered;

    /// <summary>The clock of the stall rule, in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>Whether a connection is still open.</summary>
    internal static Func<long, bool> Attached { get; set; } = ScenePresence.IsAttached;

    /// <summary>The scene a connection's body is shown in now, 0 for none.</summary>
    internal static Func<long, int> SceneOf { get; set; } = ScenePresence.SceneKeyOf;

    /// <summary>Where the check's counts line goes.</summary>
    internal static Action<string> Reporter { get; set; } = ConsoleLog.Info;

    public static void Use(GamePushesTestingRule rule) => Use(rule, sweep: true);

    internal static void Use(GamePushesTestingRule rule, bool sweep)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.gamePushes {rule} is not a rule.");
        _rule = rule;
        if (rule == GamePushesTestingRule.Ordered)
        {
            Interlocked.Exchange(ref _checks, 0);
            Interlocked.Exchange(ref _reported, null);
        }
        var sweeper = rule == GamePushesTestingRule.Ordered && sweep
            ? new Timer(static _ => SweepFromTimer(), null, SweepPeriod, SweepPeriod)
            : null;
        Interlocked.Exchange(ref _sweeper, sweeper)?.Dispose();
    }

    internal static Action<long, string>? Closer => Volatile.Read(ref _closer);

    public static Counts Read() => new(Interlocked.Read(ref _pushes), Interlocked.Read(ref _written),
        Interlocked.Read(ref _collapsed), Interlocked.Read(ref _dropped), Interlocked.Read(ref _failed),
        Interlocked.Read(ref _condemned), Interlocked.Read(ref _waves), Queues.Count, Interlocked.Read(ref _stale),
        Interlocked.Read(ref _redundant));

    /// <summary>
    /// Under Ordered, puts the push on the FIFO of every target and returns true; the note is written as the push task path writes it,
    /// after every queue lock.
    /// </summary>
    public static bool TryDeliver(
        IReadOnlyList<(long ConnectionId, Func<IReadOnlyList<byte[]>, Task> Send, int SceneKey)> targets,
        IReadOnlyList<byte[]> packets, string? note)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(packets);
        if (!Active)
            return false;
        var push = Shape(packets);
        var bounds = Volatile.Read(ref _bounds);
        var now = Clock();
        List<(long ConnectionId, int Dropped)>? condemned = null;
        Interlocked.Add(ref _pushes, targets.Count);
        foreach (var (connectionId, send, sceneKey) in targets)
        {
            var queue = Queues.GetOrAdd(connectionId, static (id, send) => new ConnectionQueue(id, send), send);
            switch (queue.Enqueue(push, sceneKey, now, bounds, out var dropped))
            {
                case Admission.Wave:
                    Interlocked.Increment(ref _waves);
                    ThreadPool.UnsafeQueueUserWorkItem(static queue => _ = queue.DrainAsync(), queue, preferLocal: false);
                    break;
                case Admission.Collapsed:
                    Interlocked.Increment(ref _collapsed);
                    break;
                case Admission.Dropped:
                    Interlocked.Increment(ref _dropped);
                    break;
                case Admission.Condemned:
                    Interlocked.Add(ref _dropped, dropped);
                    (condemned ??= []).Add((connectionId, dropped));
                    break;
            }
        }
        if (note is not null)
            ConsoleLog.Info($"Game: {note}, {targets.Count} connection(s) notified.");
        if (condemned is not null)
            ReportSlow(condemned, $"more than {bounds.HardItems} pushes or {bounds.HardBytes / 1024} KiB queued");
        return true;
    }

    internal static void Hold(long connectionId, Func<IReadOnlyList<byte[]>, Task> send, long token,
        IReadOnlyList<IReadOnlyList<byte[]>> pushes, int sceneKey)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(pushes);
        if (!Active)
            return;
        var queue = Queues.GetOrAdd(connectionId, static (id, send) => new ConnectionQueue(id, send), send);
        Interlocked.Add(ref _pushes, pushes.Count);
        var dropped = queue.Hold(token, Clock(), [.. pushes.Select(Shape)], sceneKey);
        if (dropped > 0)
            Interlocked.Add(ref _dropped, dropped);
    }

    /// <summary>Ends the hold taken with this token and starts the drain of what waits; any other hold stays.</summary>
    internal static void Release(long connectionId, long token)
    {
        if (Queues.TryGetValue(connectionId, out var queue) && queue.Release(token, Clock()))
            StartDrain(queue);
    }

    internal static void Append(long connectionId, IReadOnlyList<IReadOnlyList<byte[]>> pushes, int sceneKey)
    {
        ArgumentNullException.ThrowIfNull(pushes);
        if (!Active || pushes.Count == 0 || !Queues.TryGetValue(connectionId, out var queue))
            return;
        Interlocked.Add(ref _pushes, pushes.Count);
        var dropped = queue.Append(Clock(), [.. pushes.Select(Shape)], sceneKey, out var start);
        if (dropped > 0)
            Interlocked.Add(ref _dropped, dropped);
        if (start)
            StartDrain(queue);
    }

    private static void StartDrain(ConnectionQueue queue)
    {
        Interlocked.Increment(ref _waves);
        ThreadPool.UnsafeQueueUserWorkItem(static queue => _ = queue.DrainAsync(), queue, preferLocal: false);
    }

    /// <summary>Drops the queue of a closed connection; a push already being written finishes or fails on its own.</summary>
    public static void Forget(long connectionId)
    {
        if (Queues.TryRemove(connectionId, out var queue))
            Interlocked.Add(ref _dropped, queue.Kill());
    }

    internal static void Sweep()
    {
        var now = Clock();
        var limit = (long)StallLimit.TotalMilliseconds;
        List<(long ConnectionId, int Dropped)>? condemned = null;
        foreach (var (connectionId, queue) in Queues)
        {
            if (!Attached(connectionId))
            {
                Forget(connectionId);
                continue;
            }
            if (queue.ExpireHold(now))
                StartDrain(queue);
            if (queue.CondemnIfStalled(now, limit, out var dropped))
            {
                Interlocked.Add(ref _dropped, dropped);
                (condemned ??= []).Add((connectionId, dropped));
            }
        }
        if (condemned is not null)
            ReportSlow(condemned, $"no write for {StallLimit.TotalSeconds:0} s while pushes wait");
        if (PeerInterest.Active)
            PeerInterest.Sweep(Attached);
    }

    internal static (int Items, long Bytes, bool Dead, bool Present) Depth(long connectionId) =>
        Queues.TryGetValue(connectionId, out var queue) ? queue.Depth() : (0, 0, false, false);

    /// <summary>What the timer runs every <see cref="SweepPeriod"/> under Ordered.</summary>
    internal static void SweepFromTimer()
    {
        try
        {
            Sweep();
        }
        catch (Exception exception) when (_contain)
        {
            FaultWarning($"Game pushes: the {SweepPeriod.TotalSeconds:0} s check failed: {Battle.ArenaMatch.Describe(exception)} (faultContainment).");
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game pushes: the {SweepPeriod.TotalSeconds:0} s check failed: {exception.Message}");
        }
        try
        {
            if (ReportIfDue() is { } line)
                Reporter(line);
        }
        catch (Exception exception) when (_contain)
        {
            FaultWarning($"Game pushes: the counts line failed: {Battle.ArenaMatch.Describe(exception)} (faultContainment).");
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game pushes: the counts line failed: {exception.Message}");
        }
    }

    private static string? ReportIfDue()
    {
        if (!Active || Interlocked.Increment(ref _checks) % ReportEvery != 0)
            return null;
        var counts = Read();
        if (Interlocked.Exchange(ref _reported, counts) is Counts previous && previous == counts)
            return null;
        return $"Game pushes: {counts.Pushes} pushed, {counts.Written} written, {counts.Waves} waves, " +
            $"{counts.Collapsed} replaced, {counts.Dropped} dropped, {counts.Failed} failed, {counts.Stale} stale, " +
            $"{counts.Redundant} redundant, {counts.Condemned} slow consumer(s), {counts.Connections} queue(s).";
    }

    private static void ReportSlow(List<(long ConnectionId, int Dropped)> condemned, string reason)
    {
        var closer = Volatile.Read(ref _closer);
        foreach (var (connectionId, dropped) in condemned)
        {
            Interlocked.Increment(ref _condemned);
            ConsoleLog.Warning($"Game[{connectionId}] slow consumer ({reason}): {dropped} push(es) dropped; " +
                (closer is null
                    ? "later pushes to it are dropped until the connection ends."
                    : "the connection is closed."));
            // Not on this thread: a push is decided in another connection's read loop, under that connection's send gate, and a
            // cancellation runs its callbacks on the thread that cancels.
            if (closer is not null)
                ThreadPool.UnsafeQueueUserWorkItem(static close => Close(close), (closer, connectionId), preferLocal: false);
        }
    }

    private static void Close((Action<long, string> Closer, long ConnectionId) close)
    {
        try
        {
            close.Closer(close.ConnectionId, "slow consumer");
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game[{close.ConnectionId}] slow consumer not closed: {exception.Message}");
        }
    }

    /// <summary>
    /// The bytes and the bodies of a push: 680E and 680F carry one entity id after the opcode, 6810 a u16 count and that many ids.
    /// </summary>
    private static Push Shape(IReadOnlyList<byte[]> packets)
    {
        long bytes = 0;
        List<int>? entities = null;
        var isBody = packets.Count > 0;
        foreach (var packet in packets)
        {
            if (packet is null)
            {
                isBody = false;
                continue;
            }
            bytes += packet.Length;
            if (packet.Length < 6)
            {
                isBody = false;
                continue;
            }
            switch (BinaryPrimitives.ReadUInt16BigEndian(packet))
            {
                case PeerStops.StopOpcode when PeerStops.Relayed:
                case Walk:
                case Spawn:
                    (entities ??= []).Add(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)));
                    break;
                case TownEmote.ActionHeard when TownEmote.On:
                    (entities ??= []).Add(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)));
                    isBody = false;
                    break;
                case Removal:
                    var count = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
                    for (var index = 0; index < count && 8 + 4 * index <= packet.Length; index++)
                        (entities ??= []).Add(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4 + 4 * index)));
                    break;
                default:
                    isBody = false;
                    break;
            }
        }
        var isWalk = packets.Count == 1 && packets[0] is { Length: >= 6 } only &&
            BinaryPrimitives.ReadUInt16BigEndian(only) == Walk;
        return new Push(packets, bytes, isWalk, isBody, entities?.ToArray() ?? []);
    }

    private sealed class ConnectionQueue(long connectionId, Func<IReadOnlyList<byte[]>, Task> send)
    {
        private readonly object _gate = new();
        private readonly Queue<Item> _items = new();
        // The newest queued item that carries each body, for the 680E replacement.
        private Dictionary<int, Item>? _latest;
        private long _bytes;
        private long _progressAt;
        private int _peak;
        private bool _draining, _inFlight, _dead;
        // SceneEntry: reconcile - nothing is taken from the queue while held; the token names the scene entry.
        private bool _held;
        private long _holdToken, _heldAt, _expired;

        public Admission Enqueue(Push push, int scene, long now, Bounds bounds, out int dropped)
        {
            dropped = 0;
            lock (_gate)
            {
                if (_dead)
                    return Admission.Dropped;
                var expired = ExpireLocked(now);
                if (!expired && push.IsWalk && _items.Count >= bounds.SoftItems && _latest is not null &&
                    _latest.TryGetValue(push.Entities[0], out var newest) && newest.Push.IsWalk)
                {
                    _bytes += push.Bytes - newest.Push.Bytes;
                    newest.Push = push;
                    newest.Scene = scene;
                    return Admission.Collapsed;
                }
                if (_items.Count + 1 > bounds.HardItems || _bytes + push.Bytes > bounds.HardBytes)
                {
                    dropped = KillLocked() + 1;
                    return Admission.Condemned;
                }
                var item = new Item(push, scene);
                _items.Enqueue(item);
                _bytes += push.Bytes;
                if (_items.Count > _peak)
                    _peak = _items.Count;
                foreach (var entity in push.Entities)
                    (_latest ??= [])[entity] = item;
                if (_draining || _held)
                    return Admission.Queued;
                _draining = true;
                _progressAt = now;
                return Admission.Wave;
            }
        }

        /// <summary>Holds the queue under the token and queues the pushes; returns how many were dropped (a dead queue).</summary>
        public int Hold(long token, long now, IReadOnlyList<Push> pushes, int scene)
        {
            lock (_gate)
            {
                if (_dead)
                    return pushes.Count;
                _held = true;
                _holdToken = token;
                _heldAt = now;
                foreach (var push in pushes)
                {
                    var item = new Item(push, scene);
                    _items.Enqueue(item);
                    _bytes += push.Bytes;
                    foreach (var entity in push.Entities)
                        (_latest ??= [])[entity] = item;
                }
                if (_items.Count > _peak)
                    _peak = _items.Count;
                return 0;
            }
        }

        /// <summary>Queues the pushes behind what waits; returns how many were dropped (a dead queue).</summary>
        public int Append(long now, IReadOnlyList<Push> pushes, int scene, out bool start)
        {
            lock (_gate)
            {
                start = false;
                if (_dead)
                    return pushes.Count;
                foreach (var push in pushes)
                {
                    var item = new Item(push, scene);
                    _items.Enqueue(item);
                    _bytes += push.Bytes;
                    foreach (var entity in push.Entities)
                        (_latest ??= [])[entity] = item;
                }
                if (_items.Count > _peak)
                    _peak = _items.Count;
                start = !_held && StartLocked(now);
                return 0;
            }
        }

        /// <summary>Ends the hold of this token; true when a drain must start for what waits.</summary>
        public bool Release(long token, long now)
        {
            lock (_gate)
            {
                if (!_held || _holdToken != token)
                    return false;
                _held = false;
                return StartLocked(now);
            }
        }

        /// <summary>Ends a hold older than <see cref="HoldLimit"/>; true when a drain must start for what waits.</summary>
        public bool ExpireHold(long now)
        {
            lock (_gate)
                return ExpireLocked(now) && StartLocked(now);
        }

        private bool ExpireLocked(long now)
        {
            if (!_held || now - _heldAt < (long)HoldLimit.TotalMilliseconds)
                return false;
            _held = false;
            _expired = _holdToken;
            return true;
        }

        private bool StartLocked(long now)
        {
            if (_dead || _draining || _items.Count == 0)
                return false;
            _draining = true;
            _progressAt = now;
            return true;
        }

        /// <summary>Ends the queue; returns how many queued pushes it dropped.</summary>
        public int Kill()
        {
            lock (_gate) return KillLocked();
        }

        public bool CondemnIfStalled(long now, long limit, out int dropped)
        {
            dropped = 0;
            lock (_gate)
            {
                if (_dead || (!_inFlight && _items.Count == 0) || now - _progressAt < limit || (_held && !_inFlight))
                    return false;
                dropped = KillLocked();
                return true;
            }
        }

        public (int Items, long Bytes, bool Dead, bool Present) Depth()
        {
            lock (_gate) return (_items.Count, _bytes, _dead, true);
        }

        /// <summary>One wave: the pushes in order, each awaited before the next; no lock is held while a send runs.</summary>
        public async Task DrainAsync()
        {
            var written = false;
            while (true)
            {
                Push push;
                int scene;
                long expired;
                var now = written ? Clock() : 0;
                lock (_gate)
                {
                    if (written)
                        _progressAt = now;
                    _inFlight = false;
                    if (_dead || _items.Count == 0 || _held)
                    {
                        _draining = false;
                        if (!_dead && _peak > TrimAbove)
                        {
                            _items.TrimExcess();
                            _peak = 0;
                        }
                        return;
                    }
                    var item = _items.Dequeue();
                    push = item.Push;
                    scene = item.Scene;
                    _bytes -= push.Bytes;
                    if (_latest is not null)
                    {
                        foreach (var entity in push.Entities)
                        {
                            if (_latest.TryGetValue(entity, out var newest) && ReferenceEquals(newest, item))
                                _latest.Remove(entity);
                        }
                    }
                    _inFlight = true;
                    expired = _expired;
                    _expired = 0;
                }
                written = false;
                var packets = push.Packets;
                if (_contain)
                {
                    switch (CheckContained(push, scene, expired, ref packets))
                    {
                        case Check.Stale:
                            Interlocked.Increment(ref _stale);
                            continue;
                        case Check.Redundant:
                            Interlocked.Increment(ref _redundant);
                            continue;
                    }
                }
                else
                {
                    if (expired != 0)
                        PeerInterest.Expired(connectionId, expired);
                    if (push.IsBody && PeerInterest.Active)
                    {
                        // SceneEntry: reconcile - the recipient's scene for the stale rule and the scenes of the push's bodies, read at
                        // once.
                        var kept = PeerInterest.BeforeWrite(connectionId, packets, scene, out var left);
                        if (left)
                        {
                            Interlocked.Increment(ref _stale);
                            continue;
                        }
                        if (kept is null)
                        {
                            // The client already holds each body of this push as it is now.
                            Interlocked.Increment(ref _redundant);
                            continue;
                        }
                        packets = kept;
                    }
                    else if (scene != 0 && push.IsBody && SceneOf(connectionId) != scene)
                    {
                        // Decided while the recipient was in a scene it has left since: its 030A announced the new scene.
                        Interlocked.Increment(ref _stale);
                        continue;
                    }
                }
                // A queued global shout must not follow a player into a private scene or battle.
                if (!push.IsBody && TownChat.IsTownShoutPush(packets) && !ScenePresence.CanReceiveTownShout(connectionId))
                {
                    Interlocked.Increment(ref _stale);
                    continue;
                }
                try
                {
                    await send(packets).ConfigureAwait(false);
                    written = true;
                    Interlocked.Increment(ref _written);
                }
                catch (InvalidOperationException exception) when (_contain && exception is not ObjectDisposedException)
                {
                    // Not what a closed socket throws: the queue ends as for a gone connection (the next push starts a new one), with one
                    // warning line instead of none.
                    var dropped = 1 + Kill();
                    Interlocked.Add(ref _dropped, dropped);
                    Queues.TryRemove(new KeyValuePair<long, ConnectionQueue>(connectionId, this));
                    FaultWarning($"Game[{connectionId}] the push writer stopped: {Battle.ArenaMatch.Describe(exception)}; {dropped} " +
                        "push(es) dropped, the next push starts a new queue (faultContainment).");
                    return;
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or
                    OperationCanceledException or InvalidOperationException)
                {
                    // The connection went away between the lookup and the push: its queue ends with it.
                    Interlocked.Add(ref _dropped, 1 + Kill());
                    Queues.TryRemove(new KeyValuePair<long, ConnectionQueue>(connectionId, this));
                    return;
                }
                catch (Exception exception)
                {
                    // As a push task that faulted: this push is lost, the next one is written.
                    Interlocked.Increment(ref _failed);
                    if (_contain)
                        FaultWarning($"Game[{connectionId}] a push was not written: {Battle.ArenaMatch.Describe(exception)}; the next " +
                            "one is (faultContainment).");
                }
            }
        }

        /// <summary>Under contain: the checks of the drain, as without it.</summary>
        private Check CheckContained(Push push, int scene, long expired, ref IReadOnlyList<byte[]> packets)
        {
            try
            {
                if (expired != 0)
                    PeerInterest.Expired(connectionId, expired);
                if (push.IsBody && PeerInterest.Active)
                {
                    var kept = PeerInterest.BeforeWrite(connectionId, packets, scene, out var left);
                    if (left)
                        return Check.Stale;
                    if (kept is null)
                        return Check.Redundant;
                    packets = kept;
                    return Check.Write;
                }
                // Decided while the recipient was in a scene it has left since: its 030A announced the new scene.
                return scene != 0 && push.IsBody && SceneOf(connectionId) != scene ? Check.Stale : Check.Write;
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or InsufficientExecutionStackException))
            {
                FaultWarning($"Game[{connectionId}] the scene check of a push failed: {Battle.ArenaMatch.Describe(exception)}; " +
                    "the push is written as queued (faultContainment).");
                packets = push.Packets;
                return Check.Write;
            }
        }

        private int KillLocked()
        {
            var dropped = _items.Count;
            _dead = true;
            _draining = false;
            _inFlight = false;
            _items.Clear();
            _items.TrimExcess();
            _latest = null;
            _bytes = 0;
            return dropped;
        }
    }
}
