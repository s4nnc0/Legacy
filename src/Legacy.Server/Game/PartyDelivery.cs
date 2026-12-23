using System.Buffers.Binary;
using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The frames of the party (6B01..6B0B) to one Game connection, in one FIFO per connection.</summary>
public static class PartyDelivery
{
    /// <summary>Queued frames above which the connection is a slow consumer.</summary>
    public const int HardItems = GamePushQueue.DefaultHardItems;

    /// <summary>Queued packet bytes above which the connection is a slow consumer.</summary>
    public const long HardBytes = GamePushQueue.DefaultHardBytes;

    /// <summary>No completed write for this long while a frame waits makes the connection a slow consumer.</summary>
    public static readonly TimeSpan StallLimit = GamePushQueue.StallLimit;

    private static readonly ConcurrentDictionary<long, Line> Lines = new();

    /// <summary>The lines of slow consumers: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Faults = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The clock of the stall in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>How a slow consumer's connection is closed (<see cref="Transport.GameConnectionLinks.Close"/>).</summary>
    internal static Action<long, string> Closer { get; set; } = Transport.GameConnectionLinks.Close;

    internal static Action<long, byte[]>? SendProbe { get; set; }

    /// <summary>The way to write a frame to the connection of <paramref name="session"/>, from its encrypted session on.</summary>
    public static void Attach(GameSessionContext session, Func<GameOutboundFrame, Task> send)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(send);
        SocialPresence.HookProbe?.Invoke("PartyDelivery.Attach", session.ConnectionId);
        var line = new Line(session, send);
        Lines.AddOrUpdate(session.ConnectionId, line, (_, old) =>
        {
            old.Kill();
            return line;
        });
    }

    /// <summary>The connection ended: its FIFO and mirror are dropped.</summary>
    internal static void Forget(long connection)
    {
        if (Lines.TryRemove(connection, out var line))
            line.Kill();
    }

    /// <summary>Whether the connection has a FIFO.</summary>
    internal static bool Attached(long connection) => Lines.ContainsKey(connection);

    /// <summary>Whether the connection's FIFO has nothing queued and no drain.</summary>
    internal static bool Quiet(long connection) => !Lines.TryGetValue(connection, out var line) || line.Quiet;

    /// <summary>
    /// Queues one frame for the connection (a leaf lock: callers may hold the registry's); false when the connection has no FIFO or it is
    /// dead.
    /// </summary>
    internal static bool Enqueue(long connection, byte[] packet, PartyWire.Entry? entry = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return Lines.TryGetValue(connection, out var line) && line.Enqueue(packet);
    }

    /// <summary>The answer of a 0602 that joined.</summary>
    internal static GameOutboundFrame RosterFrame(long connection, byte[] acknowledgement, byte[] roster)
    {
        ArgumentNullException.ThrowIfNull(acknowledgement);
        ArgumentNullException.ThrowIfNull(roster);
        return new GameOutboundFrame([acknowledgement, roster], TimeSpan.Zero)
        {
            AfterWrite = () =>
            {
                if (Lines.TryGetValue(connection, out var line))
                    line.Written(roster);
            },
        };
    }

    /// <summary>Under the send gate, after a 03:01 of <paramref name="session"/>'s connection was written.</summary>
    internal static void RoomStateWritten(GameSessionContext session, PartyRoster.Block? block)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Lines.TryGetValue(session.ConnectionId, out var line))
            line.RoomStateWritten(block);
    }

    /// <summary>
    /// Under the send gate, after a battle launch (6C01 / 6C02 / 6C03) of <paramref name="session"/>'s connection was written.
    /// </summary>
    internal static void BattleEntered(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Lines.TryGetValue(session.ConnectionId, out var line))
            line.BattleEntered();
    }

    /// <summary>Whether a battle launch was written to the connection since its last 03:01.</summary>
    internal static bool InBattle(long connection) => Lines.TryGetValue(connection, out var line) && line.Launched;

    /// <summary>The stall of every FIFO (the registry's timer).</summary>
    internal static void Check()
    {
        var now = Clock();
        foreach (var line in Lines.Values)
            line.CheckStall(now);
    }

    /// <summary>Hook: drops every FIFO.</summary>
    internal static void Reset()
    {
        foreach (var connection in Lines.Keys.ToArray())
            Forget(connection);
    }

    private static void Condemn(long connection, string reason)
    {
        Lines.TryRemove(connection, out _);
        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var (id, why) = state;
            try
            {
                Closer(id, why);
            }
            catch (Exception exception)
            {
                why += $" (the close failed: {exception.GetType().Name})";
            }
            if (Faults.Admit($"party: Game[{id}] {why}; the connection is closed.") is { } line)
                ConsoleLog.Warning(line);
        }, (connection, reason), preferLocal: false);
    }

    private sealed class Line(GameSessionContext session, Func<GameOutboundFrame, Task> send)
    {
        private readonly object _gate = new();
        private readonly Queue<byte[]> _items = new();
        // Read and changed only under the connection's send gate (CanSend / AfterWrite).
        private readonly PartyMirror _mirror = new();
        // Set by a written battle launch and cleared by a written 03:01, both under the send gate.
        private bool _launched;
        private long _bytes;
        private long _progressAt;
        private bool _draining, _dead;

        public long Connection => session.ConnectionId;

        public bool Quiet
        {
            get
            {
                lock (_gate) return _dead || (!_draining && _items.Count == 0);
            }
        }

        public bool Enqueue(byte[] packet)
        {
            bool start = false, over = false;
            lock (_gate)
            {
                if (_dead)
                    return false;
                if (_items.Count + 1 > HardItems || _bytes + packet.Length > HardBytes)
                {
                    KillLocked();
                    over = true;
                }
                else
                {
                    _items.Enqueue(packet);
                    _bytes += packet.Length;
                    if (!_draining)
                    {
                        _draining = true;
                        _progressAt = Clock();
                        start = true;
                    }
                }
            }
            if (over)
            {
                Condemn(Connection, $"party FIFO over {HardItems} frames or {HardBytes} bytes");
                return false;
            }
            if (start)
                ThreadPool.UnsafeQueueUserWorkItem(static line => _ = line.DrainAsync(), this, preferLocal: false);
            return true;
        }

        private async Task DrainAsync()
        {
            while (true)
            {
                byte[] packet;
                lock (_gate)
                {
                    if (_dead || _items.Count == 0)
                    {
                        _draining = false;
                        return;
                    }
                    packet = _items.Dequeue();
                    _bytes -= packet.Length;
                }
                var frame = new GameOutboundFrame([packet], TimeSpan.Zero)
                {
                    CanSend = () => (!_launched || !PartyMirror.ChangesArray(packet)) && _mirror.Admits(packet),
                    AfterWrite = () => Written(packet),
                };
                try
                {
                    SendProbe?.Invoke(Connection, packet);
                    await send(frame).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    Forget(Connection);
                    lock (_gate)
                        _draining = false;
                    return;
                }
                lock (_gate)
                    _progressAt = Clock();
            }
        }

        /// <summary>
        /// Under the send gate: the frame is on the wire; the mirror takes it, and a removal or roster brings the connection to the
        /// registry.
        /// </summary>
        public void Written(byte[] packet)
        {
            _mirror.Apply(packet);
            if (BinaryPrimitives.ReadUInt16BigEndian(packet) is PartyWire.Left or PartyWire.Expelled or PartyWire.Disbanded or PartyWire.Roster)
                PartyRegistry.Repair(Connection, session.CharacterId, _mirror);
        }

        /// <summary>
        /// Under the send gate: a 03:01 is on the wire; the client holds the block (solo without one); the frames of its party follow.
        /// </summary>
        public void RoomStateWritten(PartyRoster.Block? block)
        {
            _launched = false;
            if (block is null)
                _mirror.Reset();
            else
                _mirror.ApplyRoomState(block.Ids, block.OwnIndex, block.LeaderByte);
            PartyRegistry.Repair(Connection, session.CharacterId, _mirror);
        }

        /// <summary>Under the send gate: a battle launch is on the wire and the client's party is empty.</summary>
        public void BattleEntered()
        {
            _launched = true;
            _mirror.Reset();
        }

        public bool Launched => _launched;

        public void CheckStall(long now)
        {
            lock (_gate)
            {
                if (_dead || !_draining || now - _progressAt <= (long)StallLimit.TotalMilliseconds)
                    return;
                KillLocked();
            }
            Condemn(Connection, $"party FIFO without a write for {StallLimit.TotalSeconds:0} s");
        }

        public (int[] Others, int Leader) Snapshot() => ([.. _mirror.Others], _mirror.LeaderId);

        public void Kill()
        {
            lock (_gate)
                KillLocked();
        }

        private void KillLocked()
        {
            _dead = true;
            _items.Clear();
            _bytes = 0;
        }
    }
}

/// <summary>
/// The client's party array as the server knows it was written: four slots of ids (0 empty, <see cref="PartyWire.Self"/> the own entry) and
/// the leader's slot, changed as the client's handlers change it.
/// </summary>
internal sealed class PartyMirror
{
    private readonly int[] _slots = [PartyWire.Self, 0, 0, 0];
    private int _leader;

    /// <summary>The ids of the other members it holds, in slot order.</summary>
    public IReadOnlyList<int> Others => [.. _slots.Where(id => id != 0 && id != PartyWire.Self)];

    /// <summary>The id on the leader's slot (<see cref="PartyWire.Self"/> when it is the own entry, 0 for an empty slot).</summary>
    public int LeaderId => _slots[_leader];

    /// <summary>Whether it holds another member of this id.</summary>
    public bool Holds(int id) => id != 0 && id != PartyWire.Self && Array.IndexOf(_slots, id) >= 0;

    public PartyMirror Copy()
    {
        var copy = new PartyMirror();
        _slots.CopyTo(copy._slots, 0);
        copy._leader = _leader;
        return copy;
    }

    /// <summary>Whether the client can take the frame now (a frame outside the roster: always).</summary>
    public bool Admits(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length < 6)
            return true;
        var id = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        return BinaryPrimitives.ReadUInt16BigEndian(packet) switch
        {
            PartyWire.Joined => !Holds(id) && Others.Count < PartyWire.Capacity - 1,
            PartyWire.Left or PartyWire.Expelled or PartyWire.Leader or PartyWire.Disbanded => id == PartyWire.Self || Holds(id),
            PartyWire.LinkLost or PartyWire.Back => Holds(id),
            _ => true,
        };
    }

    /// <summary>The frame as the client's handler applies it.</summary>
    public void Apply(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length < 3)
            return;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == PartyWire.Roster)
        {
            ApplyRoster(packet);
            return;
        }
        if (packet.Length < 6)
            return;
        var id = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        switch (opcode)
        {
            case PartyWire.Joined:
                if (_slots[1] == 0 && _slots[2] == 0 && _slots[3] == 0)
                    _leader = 0;
                var free = Array.IndexOf(_slots, 0);
                if (free >= 0)
                    _slots[free] = id;
                break;
            case PartyWire.Left or PartyWire.Expelled:
                if (id == PartyWire.Self)
                    Reset();
                else
                    Remove(id);
                break;
            case PartyWire.Leader:
                var at = Array.IndexOf(_slots, id, 0, 3);
                _leader = at >= 0 ? at : 3;
                break;
            case PartyWire.Disbanded:
                Reset();
                break;
        }
    }

    /// <summary>Whether the frame changes the client's party array (6B02, 6B03, 6B06..6B0B).</summary>
    public static bool ChangesArray(byte[] packet) =>
        packet.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(packet) is PartyWire.Joined or PartyWire.Roster or PartyWire.Left or
            PartyWire.Expelled or PartyWire.Leader or PartyWire.Disbanded or PartyWire.LinkLost or PartyWire.Back;

    /// <summary>
    /// 03:01 with a block: the slot of the own index gets the own entry, every other slot of the four the next of <paramref name="others"/>
    /// (an empty slot when none is left).
    /// </summary>
    public void ApplyRoomState(IReadOnlyList<int> others, int ownIndex, int leaderByte)
    {
        ArgumentNullException.ThrowIfNull(others);
        Array.Clear(_slots);
        var next = 0;
        for (var slot = 0; slot < _slots.Length; slot++)
            _slots[slot] = slot == ownIndex ? PartyWire.Self : next < others.Count ? others[next++] : 0;
        _leader = leaderByte == PartyRoster.LeaderIsSelf ? ownIndex : leaderByte < ownIndex ? leaderByte : leaderByte + 1;
        if (_leader is < 0 or > 3)
            _leader = 0;
    }

    public void Reset()
    {
        Array.Clear(_slots);
        _slots[0] = PartyWire.Self;
        _leader = 0;
    }

    private void Remove(int id)
    {
        var at = Array.IndexOf(_slots, id);
        if (at < 0)
            return;
        if (at == _leader)
            _leader = 0;
        else if (at < _leader)
            _leader--;
        for (var slot = at; slot < 3; slot++)
            _slots[slot] = _slots[slot + 1];
        _slots[3] = 0;
    }

    private void ApplyRoster(byte[] packet)
    {
        // [op][N][leader] N × {u32 id, u16 origin, u16 b, name, 00, u8 c}: the ids on slots 0..N-1, the own entry on slot N.
        var count = packet[2];
        var leader = packet.Length > 3 ? packet[3] : 0;
        Array.Clear(_slots);
        var at = 4;
        for (var index = 0; index < count && index < 3; index++)
        {
            if (at + 8 > packet.Length)
                break;
            _slots[index] = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at));
            at += 8;
            var end = Array.IndexOf(packet, (byte)0, at);
            at = (end < 0 ? packet.Length : end + 1) + 1;
        }
        _slots[Math.Min((int)count, 3)] = PartyWire.Self;
        _leader = leader is >= 0 and <= 3 ? leader : 0;
    }
}
