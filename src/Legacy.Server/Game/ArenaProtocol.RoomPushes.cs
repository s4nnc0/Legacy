using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The room pushes under <see cref="RoomPushesTestingRule.Serialized"/>.</summary>
public static partial class ArenaProtocol
{
    /// <summary>Tries of one push: the first and up to three after a member came between the read and the lock.</summary>
    public const int RoomPushAttempts = 4;

    /// <summary>080A reply: u16 opcode, sequence, result, room id, timer, countdown, 0, four u32 Ready values.</summary>
    private const int ReadyReplyLength = 36;

    private sealed class RoomPushState
    {
        public readonly object Gate = new();

        /// <summary>The last character read for each member of the room, dropped with the member (at most one per seat).</summary>
        public readonly Dictionary<(int Account, int Character), Character> Known = [];
    }

    private enum RoomPushKind { Room, Ready, Pick }

    private static readonly ConditionalWeakTable<ArenaRoomRegistry.Room, RoomPushState> RoomPushStates = new();
    private static volatile RoomPushesTestingRule _roomPushes = RoomPushesTestingRule.Loose;
    [ThreadStatic] private static int _roomPushGateDepth;
    private static long _roomPushCount, _roomPushRetries, _roomPushFromKnown, _roomPushLeftOut, _roomPushStaleReady;
    private static long _replyChecks, _replyRefreshed, _replyFaults;

    public static RoomPushesTestingRule RoomPushes => _roomPushes;

    /// <summary>The rule at start.</summary>
    public static void UseRoomPushes(RoomPushesTestingRule rule, GamePushesTestingRule gamePushes)
    {
        if (rule == RoomPushesTestingRule.Serialized && gamePushes != GamePushesTestingRule.Ordered)
            throw new InvalidDataException("testing.roomPushes: serialized needs testing.gamePushes: ordered.");
        UseRoomPushesHook(rule);
    }

    /// <summary>The rule alone, whatever the push queues are.</summary>
    internal static void UseRoomPushesHook(RoomPushesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.roomPushes {rule} is not a rule.");
        _roomPushes = rule;
    }

    internal static Action<ArenaRoomRegistry.Room, int>? BeforeRoomPushGate { get; set; }

    internal static Action? BeforeRoomPushEnqueue { get; set; }

    /// <summary><see cref="PushRoom"/> under Serialized; false under Loose, where the lines after the call run.</summary>
    private static bool TrySerializedRoom(ArenaRoomRegistry.Room room, long except, byte kind, IGameRepository repository,
        bool countdown, RemovedPlayer? removed = null)
    {
        if (_roomPushes != RoomPushesTestingRule.Serialized) return false;
        var decided = ArenaRoomRegistry.GenerationOf(room);
        repository = PeerRecords.Reader(repository);
        var read = new Dictionary<(int Account, int Character), Character?>();
        foreach (var member in ArenaRoomRegistry.Members(room))
            ReadOnce(read, (member.Account, member.Character), repository);
        var configuration = ArenaRoomRegistry.ConfigurationForClient(room);
        for (var attempt = 0; ; attempt++)
        {
            var missing = Serialize(room, RoomPushKind.Room, except, kind, countdown, decided, attempt, read, null, configuration, removed);
            if (missing is null) break;
            Interlocked.Increment(ref _roomPushRetries);
            foreach (var key in missing)
                ReadOnce(read, key, repository);
        }
        ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} {(kind == ArenaWireCodec.RoomJoined ? "gained" : "lost")} a player; " +
            $"{ArenaRoomRegistry.Members(room).Count} player(s) in it.");
        return true;
    }

    /// <summary><see cref="PushReady"/> under Serialized; false under Loose.</summary>
    private static bool TrySerializedReady(ArenaRoomRegistry.Room room, long except, bool countdown)
    {
        if (_roomPushes != RoomPushesTestingRule.Serialized) return false;
        Serialize(room, RoomPushKind.Ready, except, 0, countdown, ArenaRoomRegistry.GenerationOf(room), 0, null, null, null);
        return true;
    }

    /// <summary><see cref="PushPick"/> under Serialized (the 6D03 of a changed weapon); false under Loose.</summary>
    private static bool TrySerializedPick(ArenaRoomRegistry.Room room, long except,
        Func<ArenaRoomRegistry.Member, Character?> characters)
    {
        if (_roomPushes != RoomPushesTestingRule.Serialized) return false;
        Serialize(room, RoomPushKind.Pick, except, ArenaWireCodec.RoomJoined, false, ArenaRoomRegistry.GenerationOf(room),
            RoomPushAttempts - 1, null, characters, ArenaRoomRegistry.ConfigurationForClient(room));
        return true;
    }

    private static void ReadOnce(Dictionary<(int Account, int Character), Character?> read, (int Account, int Character) key,
        IGameRepository repository)
    {
        if (!read.ContainsKey(key))
            read[key] = repository.GetCharacter(key.Account, key.Character);
    }

    /// <summary>One try of a push under the room's lock.</summary>
    private static List<(int Account, int Character)>? Serialize(ArenaRoomRegistry.Room room, RoomPushKind push, long except,
        byte roomKind, bool countdown, long decided, int attempt, Dictionary<(int Account, int Character), Character?>? read,
        Func<ArenaRoomRegistry.Member, Character?>? characters, byte[]? configuration, RemovedPlayer? removed = null)
    {
        BeforeRoomPushGate?.Invoke(room, attempt);
        var state = RoomPushStates.GetValue(room, static _ => new RoomPushState());
        List<(long Connection, IReadOnlyList<byte[]> Packets)>? later = null;
        try
        {
            using (HeldConsoleLines.Hold(true))
            {
                lock (state.Gate)
                {
                    _roomPushGateDepth++;
                    try
                    {
                        var view = ArenaRoomRegistry.PushViewOf(room);
                        Character?[]? rows = null;
                        if (push != RoomPushKind.Ready)
                        {
                            rows = RoomPushCharacters(state, view, attempt, read, characters, out var missing);
                            if (missing is not null)
                                return missing;
                        }
                        Interlocked.Increment(ref _roomPushCount);
                        var timer = RoomPushTimer(room, view.Phase);
                        var stale = view.Phase != ArenaRoomRegistry.RoomPhase.Open && decided < view.Generation;
                        var message = countdown && view.Phase == ArenaRoomRegistry.RoomPhase.Countdown && decided == view.Generation;
                        var ready = push != RoomPushKind.Pick && !stale;
                        if (push != RoomPushKind.Pick && stale)
                            Interlocked.Increment(ref _roomPushStaleReady);
                        if (push == RoomPushKind.Ready && stale)
                            return null;
                        byte[]? team0 = null, team1 = null, team0Message = null;
                        if (ready)
                        {
                            var bits0 = RoomPushReady(view, 0);
                            team0 = ArenaWireCodec.BuildReadyPush(room.Id, timer, false, 0, bits0);
                            team1 = ArenaWireCodec.BuildReadyPush(room.Id, timer, false, 1, RoomPushReady(view, 1));
                            team0Message = message ? ArenaWireCodec.BuildReadyPush(room.Id, timer, true, 0, bits0) : team0;
                        }
                        foreach (var seat in view.Seats)
                        {
                            if (seat.Phase != ArenaRoomRegistry.MemberPhase.Described) continue;
                            if (push != RoomPushKind.Ready && seat.ConnectionId == except) continue;
                            var packets = new List<byte[]>(3);
                            if (rows is not null)
                                packets.Add(BuildRoomPart(room.Id, roomKind, seat.ConnectionId, removed,
                                    ArenaWireCodec.BuildDescriptorBlob(room.Id, RoomPushRows(view, rows, seat.ConnectionId), configuration!)));
                            if (ready)
                            {
                                // PushReady keeps the message from its own clicker, whose 080A reply carries it.
                                packets.Add(push == RoomPushKind.Ready && seat.ConnectionId == except ? team0! : team0Message!);
                                packets.Add(team1!);
                            }
                            if (packets.Count > 0)
                                RoomPushEnqueue(seat.ConnectionId, packets, ref later);
                        }
                        return null;
                    }
                    finally
                    {
                        _roomPushGateDepth--;
                    }
                }
            }
        }
        finally
        {
            RoomPushDeliver(later);
        }
    }

    /// <summary>The character of every seat in the view's order (null leaves a row out, as the projection before did).</summary>
    private static Character?[] RoomPushCharacters(RoomPushState state, ArenaRoomRegistry.PushView view, int attempt,
        Dictionary<(int Account, int Character), Character?>? read, Func<ArenaRoomRegistry.Member, Character?>? characters,
        out List<(int Account, int Character)>? missing)
    {
        missing = null;
        var rows = new Character?[view.Seats.Length];
        long fromKnown = 0, leftOut = 0;
        for (var index = 0; index < rows.Length; index++)
        {
            var seat = view.Seats[index];
            var key = (seat.Account, seat.Character);
            Character? character;
            if (read is not null)
            {
                if (!read.TryGetValue(key, out character))
                {
                    if (attempt < RoomPushAttempts - 1)
                        (missing ??= []).Add(key);
                    else if (state.Known.TryGetValue(key, out var known))
                    {
                        rows[index] = known;
                        fromKnown++;
                    }
                    else
                    {
                        leftOut++;
                    }
                    continue;
                }
            }
            else
            {
                character = characters!(seat.Member);
                if (character is null)
                {
                    if (state.Known.TryGetValue(key, out var last))
                    {
                        rows[index] = last;
                        fromKnown++;
                    }
                    else
                    {
                        leftOut++;
                    }
                    continue;
                }
            }
            rows[index] = character;
            if (character is not null)
                state.Known[key] = character;
        }
        if (missing is not null)
            return rows;
        // Only the members of this view stay known: a departed member's character goes with it.
        List<(int Account, int Character)>? gone = null;
        foreach (var key in state.Known.Keys)
            if (Array.FindIndex(view.Seats, seat => seat.Account == key.Account && seat.Character == key.Character) < 0)
                (gone ??= []).Add(key);
        if (gone is not null)
            foreach (var key in gone)
                state.Known.Remove(key);
        if (fromKnown > 0) Interlocked.Add(ref _roomPushFromKnown, fromKnown);
        if (leftOut > 0) Interlocked.Add(ref _roomPushLeftOut, leftOut);
        return rows;
    }

    /// <summary>The descriptor rows a recipient sees (<see cref="ArenaRoomRegistry.Project"/>, from the view).</summary>
    private static List<ArenaWireCodec.RoomPlayer> RoomPushRows(ArenaRoomRegistry.PushView view, Character?[] rows, long recipient)
    {
        var players = new List<ArenaWireCodec.RoomPlayer>(rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            if (rows[index] is not { } character) continue;
            var seat = view.Seats[index];
            players.Add(new ArenaWireCodec.RoomPlayer(seat.Team, seat.Slot, character, seat.Ready, seat.ConnectionId == recipient,
                seat.PeerId) { Pick = seat.Pick });
        }
        return players;
    }

    /// <summary>A team's four Ready values (<see cref="TeamReady"/>, from the view).</summary>
    private static bool[] RoomPushReady(ArenaRoomRegistry.PushView view, int team)
    {
        var ready = new bool[ArenaWireCodec.TeamCapacity];
        foreach (var seat in view.Seats)
            if (seat.Team == team)
                ready[seat.Slot] = seat.Ready;
        return ready;
    }

    private static int RoomPushBits(ArenaRoomRegistry.PushView view, int team)
    {
        var bits = 0;
        foreach (var seat in view.Seats)
            if (seat.Team == team && seat.Ready)
                bits |= 1 << seat.Slot;
        return bits;
    }

    /// <summary>The waiting timer while the room is open, the countdown's once it counts down (and at its launch).</summary>
    private static int RoomPushTimer(ArenaRoomRegistry.Room room, ArenaRoomRegistry.RoomPhase phase) =>
        phase == ArenaRoomRegistry.RoomPhase.Open ? ArenaRoomRegistry.PreparationTimer(room) : ArenaWireCodec.CountdownTimer;

    private static void RoomPushEnqueue(long connectionId, IReadOnlyList<byte[]> packets,
        ref List<(long Connection, IReadOnlyList<byte[]> Packets)>? later)
    {
        BeforeRoomPushEnqueue?.Invoke();
        if (GamePushQueue.Active)
            ScenePresence.TryPush(connectionId, packets, null);
        else
            (later ??= []).Add((connectionId, packets));
    }

    private static void RoomPushDeliver(List<(long Connection, IReadOnlyList<byte[]> Packets)>? later)
    {
        if (later is null) return;
        foreach (var (connection, packets) in later)
            ScenePresence.TryPush(connection, packets, null);
    }

    /// <summary>
    /// The Ready clicker's 080A under Serialized: its reply and a frame of no packets whose check runs once the reply is written.
    /// </summary>
    private static GameProtocolResult WithReadyCheck(GameProtocolResult result, long connectionId, ArenaRoomRegistry.Room room,
        int team)
    {
        if (_roomPushes != RoomPushesTestingRule.Serialized || result.Frames.Count != 1 || result.Frames[0].Packets.Count != 1)
            return result;
        var reply = result.Frames[0].Packets[0];
        if (reply.Length != ReadyReplyLength || BinaryPrimitives.ReadUInt16BigEndian(reply) != (ushort)GameOpcode.QuestRoomReady ||
            BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(6)) != 0)
            return result;
        var timer = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(14));
        var bits = 0;
        for (var slot = 0; slot < ArenaWireCodec.TeamCapacity; slot++)
            if (BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(20 + 4 * slot)) != 0)
                bits |= 1 << slot;
        var check = new GameOutboundFrame([], TimeSpan.Zero)
        {
            CanSend = () => AfterReadyReply(connectionId, room, team, timer, bits),
        };
        return new GameProtocolResult([result.Frames[0], check]);
    }

    /// <summary>Runs under the clicker's send gate after its 080A reply was written.</summary>
    private static bool AfterReadyReply(long connectionId, ArenaRoomRegistry.Room room, int team, int timer, int bits)
    {
        Interlocked.Increment(ref _replyChecks);
        List<(long Connection, IReadOnlyList<byte[]> Packets)>? later = null;
        try
        {
            var state = RoomPushStates.GetValue(room, static _ => new RoomPushState());
            using (HeldConsoleLines.Hold(true))
            {
                lock (state.Gate)
                {
                    _roomPushGateDepth++;
                    try
                    {
                        var view = ArenaRoomRegistry.PushViewOf(room);
                        if (view.Phase == ArenaRoomRegistry.RoomPhase.Launched ||
                            Array.FindIndex(view.Seats, seat => seat.ConnectionId == connectionId &&
                                seat.Phase == ArenaRoomRegistry.MemberPhase.Described) < 0)
                            return false;
                        var now = RoomPushTimer(room, view.Phase);
                        if (now == timer && RoomPushBits(view, team) == bits)
                            return false;
                        RoomPushEnqueue(connectionId, [
                            ArenaWireCodec.BuildReadyPush(room.Id, now, false, 0, RoomPushReady(view, 0)),
                            ArenaWireCodec.BuildReadyPush(room.Id, now, false, 1, RoomPushReady(view, 1)),
                        ], ref later);
                        Interlocked.Increment(ref _replyRefreshed);
                    }
                    finally
                    {
                        _roomPushGateDepth--;
                    }
                }
            }
            RoomPushDeliver(later);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A check that fails leaves the reply as it was written; it must not end the connection's sends.
            Interlocked.Increment(ref _replyFaults);
        }
        return false;
    }
}
