using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="FriendsTestingRule"/>: the Friends class 04.</summary>
public static partial class Friends
{
    private static volatile FriendsTestingRule _rule = FriendsTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.friends, set once at start in both roles).</summary>
    public static FriendsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != FriendsTestingRule.Off;

    /// <summary>
    /// Whether the block list is served: row 57 Block in the menu on another player, 040F / 0410 / 0411, and a block refusing 0404.
    /// </summary>
    public static bool Blocks => On && FriendBlocks.On;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(FriendsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.friends must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.friends.</summary>
    public static string StartLine() => _rule == FriendsTestingRule.Off
        ? "Friends: Off (the menu on another player starts no task, 040C is an empty list, the other class-04 requests unchanged)."
        : "Friends: Retail (the menu on another player and the class-04 requests reach the friends handlers first).";

    /// <summary>The C2S this class takes, each only in the length its builder gives it.</summary>
    internal const ushort BefriendRequest = 0x0404, AcceptRequest = 0x0405, DeclineRequest = 0x0406, RetractRequest = 0x0407,
        DeleteRequest = 0x0408, SharingRequest = 0x040A, ListRequest = 0x040C, ViewRequest = 0x040D, ApplicationRequest = 0x0413,
        VisitRequest = 0x0A09;

    /// <summary>The client's codes of these requests.</summary>
    internal const int DailyLimit = unchecked((int)0xFFFF1147), NotInTown = unchecked((int)0xFFFF1149),
        NotAFriend = unchecked((int)0xFFFF114D), NotFound = unchecked((int)0xFFFF114F), TargetFull = unchecked((int)0xFFFF1151),
        OwnFull = unchecked((int)0xFFFF1152), AlreadyFriends = unchecked((int)0xFFFF1153), TargetAsking = unchecked((int)0xFFFF11A9),
        ConnectionLost = unchecked((int)0xFFFF11AA), CannotRespond = unchecked((int)0xFFFF11AB), TargetReplying = unchecked((int)0xFFFF11B0),
        TooFar = unchecked((int)0xFFFF11B2), NotWithThat = unchecked((int)0xFFFF11B3), OwnRequestOpen = unchecked((int)0xFFFF11B6),
        Unable = CityMainCommands.UnableToProcess;

    /// <summary>The View answer whose (-result) mod 10000 is 1106.</summary>
    internal const int ListNotPublic = -1106;

    /// <summary>The withdrawal code of 6904 for a request the asker took back.</summary>
    internal const int Retracted = 1;

    /// <summary>The new friends a character may make in a day; 0: no daily limit.</summary>
    public const int DailyFriends = 0;

    /// <summary>The lines of requests this class answers with a fault: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>A class-04 request this module answers, ahead of the town handlers; false leaves it to them.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("Friends.TryProcess", session.ConnectionId);
        if (!On || packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        switch (opcode)
        {
            case BefriendRequest when packet.Length == 10:
                result = Befriend(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), repository);
                return true;
            case AcceptRequest when packet.Length == 10:
                result = Accept(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), repository);
                return true;
            case DeclineRequest when packet.Length == 10:
                result = Decline(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]));
                return true;
            case RetractRequest when packet.Length == 14:
                result = Retract(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]),
                    BinaryPrimitives.ReadInt32BigEndian(packet[10..]));
                return true;
            case DeleteRequest when packet.Length == 10:
                result = Delete(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), repository);
                return true;
            case ListRequest when packet.Length == 6:
                result = List(session, sequence, repository);
                return true;
            // testing.friendSharing retail: Sharing and View are served (Friends.Sharing.cs); off: the answers below.
            case SharingRequest when Shares && packet.Length == 11:
                result = Share(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), packet[10], repository);
                return true;
            case ViewRequest when Shares && packet.Length == 10:
                result = View(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), repository);
                return true;
            case SharingRequest when packet.Length == 11:
                result = Quick(session, opcode, FriendsWire.BuildAnswer(FriendsWire.Sharing, sequence, Unable));
                return true;
            case ViewRequest when packet.Length == 10:
                result = Quick(session, opcode, FriendsWire.BuildAnswer(FriendsWire.View, sequence, ListNotPublic));
                return true;
            case ApplicationRequest when packet.Length == 11:
                result = Quick(session, opcode, FriendsWire.BuildResult(sequence, Unable));
                return true;
            case VisitRequest when packet.Length == 14:
                result = Quick(session, opcode, FriendsWire.BuildResult(sequence, NotInTown));
                return true;
            default:
                return Blocks ? TryBlocks(session, opcode, sequence, packet, repository, out result) : BlocksOff(session, opcode, sequence, out result);
        }
    }

    private static GameProtocolResult Quick(GameSessionContext session, ushort opcode, byte[] answer)
    {
        Note($"friends: Game[{session.ConnectionId}] 0x{opcode:X4} answered at once (not served).");
        return GameProtocolResult.One(answer);
    }

    /// <summary>The friend list: the stored friends (the list of before when the storage keeps none or cannot be read).</summary>
    private static GameProtocolResult List(GameSessionContext session, int sequence, IGameRepository repository)
    {
        if (!FriendStore.Supports(repository))
            return GameProtocolResult.One(GameWireCodec.BuildFriends(sequence));
        IReadOnlyList<FriendEntry> friends;
        try
        {
            friends = FriendStore.Of(repository, Key(session));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 040C: the friend list is not read ({exception.GetType().Name}); an empty list.");
            return GameProtocolResult.One(GameWireCodec.BuildFriends(sequence));
        }
        var shown = friends.Take(FriendStore.Limit).ToArray();
        var states = FriendPresence.Of(shown.Select(friend => friend.CharacterId));
        if (CommunicationSettings.On) FriendPresence.ShowAway(states);
        var rows = shown.Select(friend => FriendsWire.RowOf(friend.CharacterId, friend.Name, friend.Origin,
            states.GetValueOrDefault(friend.CharacterId, FriendsWire.Absent))).ToArray();
        // testing.friendSharing retail: the row's Open / Closed column.
        if (Shares && OpenTo(session, repository) is { Count: > 0 } open) rows = [.. shown.Zip(rows, (friend, row) => row with { Open = open.Contains(friend.CharacterId) })];
        int Count(byte state) => rows.Count(row => row.Status == state);
        Note($"friends: Game[{session.ConnectionId}] list ({rows.Length} rows: {Count(FriendsWire.Town)} town, {Count(FriendsWire.Preparing)} preparing, " +
            $"{Count(FriendsWire.InAction)} in action, {Count(FriendsWire.InBattle)} in battle, {Count(FriendsWire.Absent)} absent).");
        return GameProtocolResult.One(FriendsWire.BuildList(sequence, rows));
    }

    /// <summary>Delete: both rows of the friendship, then 0402 [seq][0]; 0xFFFF114D for an id that is no friend.</summary>
    private static GameProtocolResult Delete(GameSessionContext session, int sequence, int id, IGameRepository repository)
    {
        if (!SocialId.TryCharacter(id, out var friend) || friend == session.CharacterId)
            return Refuse(session, DeleteRequest, sequence, NotAFriend);
        if (!FriendStore.Supports(repository))
            return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Done, sequence, Unable));
        FriendOutcome outcome;
        try
        {
            outcome = FriendStore.Unfriend(repository, Key(session), friend);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 0408: the friend list is not written ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Done, sequence, Unable));
        }
        if (outcome != FriendOutcome.Applied)
            return Refuse(session, DeleteRequest, sequence, outcome == FriendOutcome.Unsupported ? Unable : NotAFriend);
        // The rows of the pair changed: neither character's blocks are held any longer.
        FriendBlocks.Invalidate(session.CharacterId, friend);
        CommunicationSettings.FriendsChanged(session.CharacterId, friend, friends: false);
        Note($"friends: Game[{session.ConnectionId}] delete (2 rows).");
        return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Done, sequence, 0));
    }

    private static GameProtocolResult Refuse(GameSessionContext session, ushort opcode, int sequence, int code)
    {
        Note($"friends: Game[{session.ConnectionId}] 0x{opcode:X4} refused with 0x{code:X8}.");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, code));
    }

    private static GameProtocolResult Refuse(GameSessionContext session, ushort opcode, int sequence, int code, int count)
    {
        Note($"friends: Game[{session.ConnectionId}] 0x{opcode:X4} refused with 0x{code:X8} ({count}).");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, code, count));
    }

    private static FriendKey Key(GameSessionContext session) => new(session.AccountId, session.CharacterId);

    /// <summary>A push to one connection, outside every lock of this class.</summary>
    private static void Push(long connection, byte[] packet)
    {
        PushProbe?.Invoke(connection, packet);
        ScenePresence.TryPush(connection, [packet], null);
    }

    /// <summary>One line of a finished request, outside every lock of this class.</summary>
    private static void Note(string line)
    {
        PushProbe?.Invoke(0, []);
        ConsoleLog.Info(line);
    }

    private static void Fault(string line)
    {
        PushProbe?.Invoke(0, []);
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }

    internal static Action<long, byte[]>? PushProbe { get; set; }
}
