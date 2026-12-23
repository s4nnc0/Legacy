using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>
/// Scene entry under <see cref="SceneEntryTestingRule.Reconcile"/>: which other players' bodies the client of each Game connection holds,
/// and the pushes that make that the players of its scene.
/// </summary>
public static class PeerInterest
{
    /// <summary>Bodies the client's map holds.</summary>
    public const int MaximumHeld = 0x834;

    /// <summary>Ids one 6810 carries at most; above it the client drops the whole packet.</summary>
    public const int RemovalLimit = 0x40;

    private const ushort Walk = 0x680E, Spawn = 0x680F, Removal = 0x6810;

    private static readonly ConcurrentDictionary<long, Viewer> Viewers = new();
    // The newest registration of each body id; the scene of its connection is read from ScenePresence when a push is written.
    private static readonly ConcurrentDictionary<int, Body> Bodies = new();
    private static SceneEntryTestingRule _rule = SceneEntryTestingRule.Legacy;
    private static long _tokens, _registrations;
    private static long _announced, _entered, _unannounced, _missed, _gone, _heldSpawns, _heldRemovals, _unheldRemovals,
        _unheldWalks, _absent, _renewed, _crossed, _fillers, _expired, _recovered, _overflow;

    /// <summary>Announced: 030A answers whose list is kept.</summary>
    public readonly record struct Counts(long Announced, long Entered, long Unannounced, long Missed, long Gone,
        long HeldSpawns, long HeldRemovals, long UnheldRemovals, long UnheldWalks, long Absent, long Renewed, long Crossed,
        long Fillers, long Expired, long Recovered, long Overflow, int Viewers, int Bodies);

    /// <summary>The newest registration of a body id: its connection, its scene (0: none shared) and its number.</summary>
    private readonly record struct Body(long Connection, int SceneKey, long Registration);

    /// <summary>What one connection's client holds, as far as <see cref="Tracked"/> says.</summary>
    private sealed class Viewer
    {
        public readonly object Gate = new();

        /// <summary>The peer bodies the client holds as wanted, each with the registration it was written under.</summary>
        public readonly Dictionary<int, long> Held = [];

        /// <summary>False until a 030A with a kept list is written, and after a registration without one.</summary>
        public bool Tracked;

        /// <summary>Raised when a 030A with a kept list is written and when a registration without one is made.</summary>
        public long Epoch;

        /// <summary>The kept list of the newest 030A answer, until its write.</summary>
        public Entry? Pending;
    }

    private sealed class Entry(long token, GameSessionContext session, int sceneKey, int[] announced)
    {
        public long Token { get; } = token;
        public GameSessionContext Session { get; } = session;
        public int SceneKey { get; } = sceneKey;

        /// <summary>The announced peer ids, in ascending order.</summary>
        public int[] Announced { get; } = announced;

        /// <summary>True once the registration of this answer is made.</summary>
        public bool Registered;

        /// <summary>True once the hold of this answer ran out before the answer was written.</summary>
        public bool Expired;
    }

    /// <summary>A body a push names, as it is when the push is about to be written.</summary>
    private struct Look
    {
        public int Id;
        public long Registration;
        public bool Present;
    }

    private enum Holding { New, Same, Renewed }

    public static SceneEntryTestingRule Rule => _rule;

    /// <summary>True under Reconcile with the ordered push queue; otherwise every call leaves everything as it is.</summary>
    public static bool Active => _rule == SceneEntryTestingRule.Reconcile && GamePushQueue.Active;

    internal static Action<long>? AnnouncedHook { get; set; }

    internal static Action<long>? EnteredHook { get; set; }

    internal static Action<long, bool>? MeasuringHook { get; set; }

    internal static int HeldLimit { get; set; } = MaximumHeld;

    public static void Use(SceneEntryTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.sceneEntry {rule} is not a rule.");
        _rule = rule;
    }

    public static Counts Read() => new(Interlocked.Read(ref _announced), Interlocked.Read(ref _entered),
        Interlocked.Read(ref _unannounced), Interlocked.Read(ref _missed), Interlocked.Read(ref _gone),
        Interlocked.Read(ref _heldSpawns), Interlocked.Read(ref _heldRemovals), Interlocked.Read(ref _unheldRemovals),
        Interlocked.Read(ref _unheldWalks), Interlocked.Read(ref _absent), Interlocked.Read(ref _renewed),
        Interlocked.Read(ref _crossed), Interlocked.Read(ref _fillers), Interlocked.Read(ref _expired),
        Interlocked.Read(ref _recovered), Interlocked.Read(ref _overflow), Viewers.Count, Bodies.Count);

    /// <summary>The 030A answer of a town scene with the peer ids of its announced list.</summary>
    public static GameProtocolResult Announce(GameSessionContext session, int sceneKey, IReadOnlyList<int> peers,
        GameProtocolResult response)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(peers);
        ArgumentNullException.ThrowIfNull(response);
        AnnouncedHook?.Invoke(session.ConnectionId);
        if (!Active || response.Frames.Count == 0)
            return response;
        int[] announced = [.. peers];
        Array.Sort(announced);
        var entry = new Entry(Interlocked.Increment(ref _tokens), session, sceneKey, announced);
        var viewer = Viewers.GetOrAdd(session.ConnectionId, static _ => new Viewer());
        lock (viewer.Gate)
            viewer.Pending = entry;
        Interlocked.Increment(ref _announced);
        var connectionId = session.ConnectionId;
        var frame = response.Frames[0];
        var before = frame.CanSend;
        return new([frame with { CanSend = () => AnswerWritten(connectionId, entry, before is null || before()) },
            .. response.Frames.Skip(1)]);
    }

    /// <summary>
    /// The registration of a connection's body (<paramref name="entityId"/>) in a scene, called under ScenePresence's lock with the bodies
    /// it sees there.
    /// </summary>
    public static void Entered(long connectionId, Func<IReadOnlyList<byte[]>, Task> send, int entityId, int sceneKey,
        int[] arrived)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(arrived);
        if (!Active)
            return;
        EnteredHook?.Invoke(connectionId);
        // A scene answered again keeps the registration: its 680F does nothing for a client that holds the body.
        var registration = Bodies.TryGetValue(entityId, out var known) && known.Connection == connectionId &&
            known.SceneKey == sceneKey
                ? known.Registration
                : Interlocked.Increment(ref _registrations);
        Bodies[entityId] = new Body(connectionId, sceneKey, registration);
        if (!Viewers.TryGetValue(connectionId, out var viewer))
            return;
        Entry? entry;
        lock (viewer.Gate)
        {
            entry = viewer.Pending;
            if (entry is null || entry.Registered || entry.SceneKey != sceneKey || sceneKey == 0)
            {
                // The answer of this registration carries no peer: whatever is written after it lands on a map without peers, whatever
                // before it is emptied by it.
                viewer.Tracked = false;
                viewer.Pending = null;
                viewer.Epoch++;
                entry = null;
            }
            else
            {
                entry.Registered = true;
            }
        }
        if (entry is null)
        {
            Interlocked.Increment(ref _unannounced);
            return;
        }
        Array.Sort(arrived);
        var pushes = Corrections(entry.Announced, arrived, out var missed, out var gone);
        Interlocked.Increment(ref _entered);
        Interlocked.Add(ref _missed, missed);
        Interlocked.Add(ref _gone, gone);
        GamePushQueue.Hold(connectionId, send, entry.Token, pushes, sceneKey);
    }

    internal static IReadOnlyList<byte[]>? BeforeWrite(long connectionId, IReadOnlyList<byte[]> packets, int decided,
        out bool stale)
    {
        ArgumentNullException.ThrowIfNull(packets);
        var viewer = Viewers.GetOrAdd(connectionId, static _ => new Viewer());
        var count = Named(packets, []);
        Span<Look> bodies = count <= RemovalLimit ? stackalloc Look[count] : new Look[count];
        Named(packets, bodies);
        while (true)
        {
            long epoch;
            using (Diagnostics.LockProbe.Hold(viewer.Gate, Diagnostics.LockProbe.Site.View))
                epoch = viewer.Epoch;
            // Read outside the view's lock (ScenePresence's lock is taken before a view's lock, never after it), and read again when a 030A
            // was written meanwhile.
            MeasuringHook?.Invoke(connectionId, false);
            var here = Locate(connectionId, bodies);
            MeasuringHook?.Invoke(connectionId, true);
            stale = decided != 0 && here != decided;
            if (stale)
                return null;
            using (Diagnostics.LockProbe.Hold(viewer.Gate, Diagnostics.LockProbe.Site.View))
            {
                if (viewer.Epoch != epoch)
                    continue;
                if (viewer.Pending is { Registered: true, Expired: false })
                {
                    // Taken from the queue before this registration held it, so decided before it.
                    Interlocked.Increment(ref _crossed);
                    return null;
                }
                var kept = viewer.Tracked ? Converge(viewer, packets, bodies) : Untracked(packets, bodies, here);
                return kept.Count == 0 ? null : new PushWrite(viewer, packets, kept, epoch);
            }
        }
    }

    /// <summary>A hold released after <see cref="GamePushQueue.HoldLimit"/> without its 030A.</summary>
    internal static void Expired(long connectionId, long token)
    {
        Interlocked.Increment(ref _expired);
        if (!Viewers.TryGetValue(connectionId, out var viewer))
            return;
        lock (viewer.Gate)
        {
            // The answer may have been written without its list (a frame built again without CanSend), or may still come after what the
            // queue writes now.
            if (viewer.Pending is { } pending && pending.Token == token)
            {
                pending.Expired = true;
                viewer.Tracked = false;
            }
        }
    }

    /// <summary>Forgets the views and the bodies of connections that are closed.</summary>
    internal static void Sweep(Func<long, bool> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);
        foreach (var connectionId in Viewers.Keys)
        {
            if (!attached(connectionId))
                Viewers.TryRemove(connectionId, out _);
        }
        foreach (var body in Bodies)
        {
            if (!attached(body.Value.Connection))
                Bodies.TryRemove(body);
        }
    }

    /// <summary>Under the connection's send gate, right before the 030A frame is written, or left out when refused.</summary>
    private static bool AnswerWritten(long connectionId, Entry entry, bool send)
    {
        if (Viewers.TryGetValue(connectionId, out var viewer))
        {
            bool late;
            lock (viewer.Gate)
            {
                if (ReferenceEquals(viewer.Pending, entry))
                    viewer.Pending = null;
                late = send && entry.Expired;
                if (!send)
                    viewer.Tracked = false;
                else if (!late)
                    Track(viewer, entry);
            }
            if (late)
                Recover(connectionId, viewer, entry);
        }
        GamePushQueue.Release(connectionId, entry.Token);
        return send;
    }

    /// <summary>The view becomes the announced list of a written 030A, each body under its newest registration.</summary>
    private static void Track(Viewer viewer, Entry entry)
    {
        viewer.Epoch++;
        viewer.Held.Clear();
        if (viewer.Held.EnsureCapacity(0) > 4 * ScenePresence.MaximumPeersPerScene)
            viewer.Held.TrimExcess();
        foreach (var id in entry.Announced)
            viewer.Held[id] = Bodies.TryGetValue(id, out var body) ? body.Registration : 0;
        viewer.Tracked = true;
    }

    /// <summary>
    /// The 030A of an answer whose hold ran out before it, written with its list: what the queue wrote meanwhile was emptied by it.
    /// </summary>
    private static void Recover(long connectionId, Viewer viewer, Entry entry)
    {
        var here = ScenePresence.SceneKeyOf(connectionId);
        int[]? present = here != 0 && here == entry.SceneKey
            ? [.. ScenePresence.VisibleEntityIds(entry.Session, here)]
            : null;
        lock (viewer.Gate)
        {
            if (present is null)
            {
                viewer.Epoch++;
                viewer.Tracked = false;
            }
            else
            {
                Track(viewer, entry);
            }
        }
        if (present is null)
            return;
        Array.Sort(present);
        var pushes = Corrections(entry.Announced, present, out var missed, out var gone);
        Interlocked.Increment(ref _recovered);
        Interlocked.Add(ref _missed, missed);
        Interlocked.Add(ref _gone, gone);
        GamePushQueue.Append(connectionId, pushes, here);
    }

    private static IReadOnlyList<IReadOnlyList<byte[]>> Corrections(int[] announced, int[] present, out int missed,
        out int gone)
    {
        List<int>? leaving = null, arriving = null;
        int a = 0, p = 0;
        while (a < announced.Length || p < present.Length)
        {
            if (p == present.Length || (a < announced.Length && announced[a] < present[p]))
                (leaving ??= []).Add(announced[a++]);
            else if (a == announced.Length || present[p] < announced[a])
                (arriving ??= []).Add(present[p++]);
            else
            {
                a++;
                p++;
            }
        }
        missed = arriving?.Count ?? 0;
        gone = leaving?.Count ?? 0;
        if (missed == 0 && gone == 0)
            return [];
        var pushes = new List<IReadOnlyList<byte[]>>(missed + (gone + RemovalLimit - 1) / RemovalLimit);
        if (leaving is not null)
        {
            foreach (var chunk in leaving.Chunk(RemovalLimit))
                pushes.Add([GameWireCodec.BuildEntityRemoval(chunk)]);
        }
        if (arriving is not null)
        {
            foreach (var id in arriving)
                pushes.Add([ScenePresence.BuildSpawn(id)]);
        }
        return pushes;
    }

    /// <summary>
    /// The peer bodies a push names (680F, 680E, 6810), in its order, written to <paramref name="bodies"/> when it is large enough; how
    /// many.
    /// </summary>
    private static int Named(IReadOnlyList<byte[]> packets, Span<Look> bodies)
    {
        var named = 0;
        foreach (var packet in packets)
        {
            switch (Opcode(packet))
            {
                case Spawn or Walk when Peer(packet, out var id):
                    if (named < bodies.Length)
                        bodies[named].Id = id;
                    named++;
                    break;
                case Removal when RemovalCount(packet) is > 0 and var total:
                    for (var index = 0; index < total; index++)
                    {
                        var removed = RemovalId(packet, index);
                        if (!IsPeer(removed))
                            continue;
                        if (named < bodies.Length)
                            bodies[named].Id = removed;
                        named++;
                    }
                    break;
            }
        }
        return named;
    }

    /// <summary>Whether a push names this body.</summary>
    private static bool Names(IReadOnlyList<byte[]> packets, int id)
    {
        foreach (var packet in packets)
        {
            switch (Opcode(packet))
            {
                case Spawn or Walk when Peer(packet, out var named) && named == id:
                    return true;
                case Removal when RemovalCount(packet) is > 0 and var total:
                    for (var index = 0; index < total; index++)
                    {
                        if (RemovalId(packet, index) == id)
                            return true;
                    }
                    break;
            }
        }
        return false;
    }

    /// <summary>
    /// The connection's scene now and, for each body, whether it is registered there and under which registration: the scenes are read
    /// under one hold of ScenePresence's lock.
    /// </summary>
    private static int Locate(long connectionId, Span<Look> bodies)
    {
        Span<long> owners = bodies.Length <= RemovalLimit ? stackalloc long[bodies.Length] : new long[bodies.Length];
        Span<int> scenes = bodies.Length <= RemovalLimit ? stackalloc int[bodies.Length] : new int[bodies.Length];
        for (var index = 0; index < bodies.Length; index++)
        {
            var known = Bodies.TryGetValue(bodies[index].Id, out var body);
            owners[index] = known ? body.Connection : 0;
            bodies[index].Registration = known ? body.Registration : 0;
        }
        int here;
        if (Diagnostics.LockProbe.SceneGate is { } sceneGate)
        {
            // The probe takes ScenePresence's own lock first; SceneKeysOf takes it again (re-entrant) under one hold.
            using (Diagnostics.LockProbe.Hold(sceneGate, Diagnostics.LockProbe.Site.Scene))
                here = ScenePresence.SceneKeysOf(connectionId, owners, scenes);
        }
        else
            here = ScenePresence.SceneKeysOf(connectionId, owners, scenes);
        for (var index = 0; index < bodies.Length; index++)
            bodies[index].Present = here != 0 && bodies[index].Registration != 0 && scenes[index] == here;
        return here;
    }

    private static Look Find(ReadOnlySpan<Look> bodies, int id)
    {
        foreach (var body in bodies)
        {
            if (body.Id == id)
                return body;
        }
        return default;
    }

    /// <summary>The body is held from now on under its newest registration; what the client held of it before.</summary>
    private static Holding Admit(Viewer viewer, Look body)
    {
        if (!viewer.Held.TryGetValue(body.Id, out var held))
        {
            viewer.Held[body.Id] = body.Registration;
            return Holding.New;
        }
        if (held == body.Registration)
            return Holding.Same;
        viewer.Held[body.Id] = body.Registration;
        return Holding.Renewed;
    }

    /// <summary>
    /// The packets that bring each body of a push to where it is, in the push's order, the view updated as the client will be.
    /// </summary>
    private static IReadOnlyList<byte[]> Converge(Viewer viewer, IReadOnlyList<byte[]> packets, ReadOnlySpan<Look> bodies)
    {
        var output = new Output(packets);
        for (var index = 0; index < packets.Count; index++)
        {
            var packet = packets[index];
            switch (Opcode(packet))
            {
                case Spawn when Peer(packet, out var spawned):
                    var spawn = Find(bodies, spawned);
                    if (!spawn.Present)
                    {
                        output.Drop();
                        Leave(viewer, ref output, spawned);
                        break;
                    }
                    switch (Admit(viewer, spawn))
                    {
                        case Holding.New:
                            output.Keep(index);
                            break;
                        case Holding.Same:
                            output.Drop();
                            Interlocked.Increment(ref _heldSpawns);
                            break;
                        default:
                            Interlocked.Increment(ref _renewed);
                            output.Add(GameWireCodec.BuildEntityRemoval(spawned));
                            output.Keep(index);
                            break;
                    }
                    break;
                case Walk when Peer(packet, out var walker):
                    var walk = Find(bodies, walker);
                    if (!walk.Present)
                    {
                        output.Drop();
                        Leave(viewer, ref output, walker);
                        break;
                    }
                    switch (Admit(viewer, walk))
                    {
                        case Holding.New:
                            Interlocked.Increment(ref _unheldWalks);
                            output.Add(ScenePresence.BuildSpawn(walker));
                            break;
                        case Holding.Renewed:
                            Interlocked.Increment(ref _renewed);
                            output.Add(GameWireCodec.BuildEntityRemoval(walker));
                            output.Add(ScenePresence.BuildSpawn(walker));
                            break;
                    }
                    output.Keep(index);
                    break;
                case Removal when RemovalCount(packet) is > 0 and var total:
                    List<int>? removed = null, spawns = null;
                    for (var item = 0; item < total; item++)
                    {
                        var id = RemovalId(packet, item);
                        if (!IsPeer(id))
                        {
                            (removed ??= []).Add(id);
                            continue;
                        }
                        var body = Find(bodies, id);
                        if (!body.Present)
                        {
                            if (viewer.Held.Remove(id))
                                (removed ??= []).Add(id);
                            else
                                Interlocked.Increment(ref _unheldRemovals);
                            continue;
                        }
                        switch (Admit(viewer, body))
                        {
                            case Holding.New:
                                (spawns ??= []).Add(id);
                                break;
                            case Holding.Same:
                                Interlocked.Increment(ref _heldRemovals);
                                break;
                            default:
                                Interlocked.Increment(ref _renewed);
                                (removed ??= []).Add(id);
                                (spawns ??= []).Add(id);
                                break;
                        }
                    }
                    if (spawns is null && removed?.Count == total)
                    {
                        output.Keep(index);
                        break;
                    }
                    output.Drop();
                    if (removed is not null)
                        output.Add(removed.Count == total ? packet : GameWireCodec.BuildEntityRemoval([.. removed]));
                    if (spawns is not null)
                    {
                        foreach (var id in spawns)
                            output.Add(ScenePresence.BuildSpawn(id));
                    }
                    break;
                default:
                    output.Keep(index);
                    break;
            }
        }
        if (viewer.Held.Count > HeldLimit)
        {
            viewer.Tracked = false;
            Interlocked.Increment(ref _overflow);
        }
        return output.Result;
    }

    private static void Leave(Viewer viewer, ref Output output, int id)
    {
        Interlocked.Increment(ref _absent);
        if (viewer.Held.Remove(id))
            output.Add(GameWireCodec.BuildEntityRemoval(id));
    }

    private static IReadOnlyList<byte[]> Untracked(IReadOnlyList<byte[]> packets, ReadOnlySpan<Look> bodies, int here)
    {
        if (here == 0)
            return [];
        var output = new Output(packets);
        for (var index = 0; index < packets.Count; index++)
        {
            var packet = packets[index];
            if (Opcode(packet) is Spawn or Walk && Peer(packet, out var id) && !Find(bodies, id).Present)
            {
                Interlocked.Increment(ref _absent);
                output.Drop();
            }
            else
            {
                output.Keep(index);
            }
        }
        return output.Result;
    }

    /// <summary>The first read of a body push's packets, under the connection's send gate and the view's lock.</summary>
    private static IReadOnlyList<byte[]> OnWrite(Viewer viewer, IReadOnlyList<byte[]> original, IReadOnlyList<byte[]> kept,
        long epoch)
    {
        if (epoch == viewer.Epoch)
            return kept;
        Interlocked.Increment(ref _crossed);
        Interlocked.Increment(ref _fillers);
        return [GameWireCodec.BuildEntityRemoval(Unheld(viewer, original))];
    }

    /// <summary>The first peer id neither held nor named by the push.</summary>
    private static int Unheld(Viewer viewer, IReadOnlyList<byte[]> original)
    {
        var unheld = ScenePresence.FirstEntityId;
        while (viewer.Held.ContainsKey(unheld) || Names(original, unheld))
            unheld++;
        return unheld;
    }

    private static ushort Opcode(byte[] packet) =>
        PeerStops.AsWalk(packet) ? Walk :
        packet is { Length: >= 2 } ? BinaryPrimitives.ReadUInt16BigEndian(packet) : (ushort)0;

    /// <summary>680F and 680E carry the body's id right after the opcode.</summary>
    private static bool Peer(byte[] packet, out int id)
    {
        id = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)) : 0;
        return IsPeer(id);
    }

    private static bool IsPeer(int id) => id is >= ScenePresence.FirstEntityId and <= ScenePresence.LastEntityId;

    /// <summary>6810: u16 count, then that many u32 ids; -1 for any other shape.</summary>
    private static int RemovalCount(byte[] packet)
    {
        if (packet.Length < 4)
            return -1;
        var count = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
        return count == 0 || packet.Length != 4 + 4 * count ? -1 : count;
    }

    private static int RemovalId(byte[] packet, int index) =>
        BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4 + 4 * index));

    /// <summary>The packets a push is written as: the push's own list until one of them is left out, replaced or added to.</summary>
    private struct Output
    {
        private readonly IReadOnlyList<byte[]> _packets;
        private List<byte[]>? _changed;
        private int _kept;

        public Output(IReadOnlyList<byte[]> packets) => _packets = packets;

        public readonly IReadOnlyList<byte[]> Result => _changed ?? _packets;

        /// <summary>The push's packet at this index, as it is.</summary>
        public void Keep(int index)
        {
            if (_changed is null && index == _kept)
                _kept++;
            else
                Changed().Add(_packets[index]);
        }

        public void Add(byte[] packet) => Changed().Add(packet);

        /// <summary>The push's packet at the current index is not written as it is.</summary>
        public void Drop() => Changed();

        private List<byte[]> Changed()
        {
            if (_changed is null)
            {
                _changed = new List<byte[]>(_packets.Count + 2);
                for (var index = 0; index < _kept; index++)
                    _changed.Add(_packets[index]);
            }
            return _changed;
        }
    }

    /// <summary>A body push handed to the connection's send.</summary>
    private sealed class PushWrite(Viewer viewer, IReadOnlyList<byte[]> original, IReadOnlyList<byte[]> kept, long epoch)
        : IReadOnlyList<byte[]>
    {
        private IReadOnlyList<byte[]>? _settled;

        private IReadOnlyList<byte[]> Settled
        {
            get
            {
                if (Volatile.Read(ref _settled) is { } settled)
                    return settled;
                using (Diagnostics.LockProbe.Hold(viewer.Gate, Diagnostics.LockProbe.Site.View))
                    return _settled ??= OnWrite(viewer, original, kept, epoch);
            }
        }

        public int Count => Settled.Count;

        public byte[] this[int index] => Settled[index];

        public IEnumerator<byte[]> GetEnumerator() => Settled.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
