using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="PartyTestingRule"/>: the party of up to four players.</summary>
public static partial class Party
{
    private static volatile PartyTestingRule _rule = PartyTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.party, set once at start in both roles).</summary>
    public static PartyTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != PartyTestingRule.Off;

    /// <summary>Whether the menu on another player offers row 55 Party Invite (its 0601 is served under retail).</summary>
    public static bool Invites => On;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(PartyTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.party must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.party.</summary>
    public static string StartLine() => _rule == PartyTestingRule.Off
        ? "Party: Off (no party: every class-06 request reaches no handler and the room state carries no other member)."
        : "Party: Retail (the class-06 requests reach the party handlers first and the room state carries the party block).";

    /// <summary>The C2S of the class, each only in the length its builder gives it.</summary>
    internal const ushort InviteRequest = 0x0601, AcceptRequest = 0x0602, DeclineRequest = 0x0603, RetractRequest = 0x0604,
        ExpelRequest = 0x0605, LeaveRequest = 0x0606, DelegateRequest = 0x0607, DisbandRequest = 0x0608;

    /// <summary>The client's codes of these requests.</summary>
    internal const int NoMembers = unchecked((int)0xFFFF10EC), Full = unchecked((int)0xFFFF10ED), InParty = unchecked((int)0xFFFF10EE),
        NotLeader = unchecked((int)0xFFFF10EF), OtherCamp = unchecked((int)0xFFFF116E), TargetInviting = unchecked((int)0xFFFF11A9),
        ConnectionLost = unchecked((int)0xFFFF11AA), CannotRespond = unchecked((int)0xFFFF11AB), TargetReplying = unchecked((int)0xFFFF11B0),
        TooFar = unchecked((int)0xFFFF11B2), NotWithThat = unchecked((int)0xFFFF11B3), NotThere = unchecked((int)0xFFFF11B4),
        OwnRequestOpen = unchecked((int)0xFFFF11B6), Unable = CityMainCommands.UnableToProcess;

    /// <summary>The withdrawal reason of 6B05 for an invitation the inviter took back or that ran out.</summary>
    internal const int Retracted = 1;

    /// <summary>Whether an invitation to a character of another camp is refused; a camp of 0 is never refused.</summary>
    public const bool RefusesOtherCamp = true;

    /// <summary>The lines of requests this class answers with a fault: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    internal static Action? LineProbe { get; set; }

    /// <summary>A class-06 request this module answers, ahead of the town handlers; false leaves it to them.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("Party.TryProcess", session.ConnectionId);
        if (!On || packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        // 0509 (town) and 0572 (room): the party line, to the other members (PartyChat).
        if (opcode is PartyChat.TownRequest or PartyChat.RoomRequest)
            return PartyChat.TryProcess(session, packet, repository);
        if (opcode is < InviteRequest or > DisbandRequest)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var length = opcode switch
        {
            RetractRequest => 14,
            LeaveRequest or DisbandRequest => 6,
            _ => 10,
        };
        if (packet.Length != length)
        {
            Fault($"party: Game[{session.ConnectionId}] 0x{opcode:X4} of {packet.Length} bytes (its builder gives {length}).");
            // A negative code with sequence 0 would end any running task of the client: 0 then.
            result = GameProtocolResult.One(PartyWire.BuildResult(sequence, sequence == 0 ? 0 : Unable));
            return true;
        }
        var id = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : 0;
        result = opcode switch
        {
            InviteRequest => Invite(session, sequence, id, repository),
            AcceptRequest => Accept(session, sequence, id),
            DeclineRequest => Decline(session, sequence, id),
            RetractRequest => Retract(session, sequence, id, BinaryPrimitives.ReadInt32BigEndian(packet[10..])),
            ExpelRequest => Answer(session, opcode, sequence, PartyRegistry.Expel(session.CharacterId, id)),
            LeaveRequest => Answer(session, opcode, sequence, PartyRegistry.Leave(session.CharacterId)),
            DelegateRequest => Answer(session, opcode, sequence, PartyRegistry.Delegate(session.CharacterId, id)),
            _ => Answer(session, opcode, sequence, PartyRegistry.Disband(session.CharacterId)),
        };
        return true;
    }

    private static GameProtocolResult Invite(GameSessionContext session, int sequence, int body, IGameRepository repository)
    {
        if (ScenePresence.PeerInScene(session, body, out var targetSession, out var self) is not { } peer || targetSession is null ||
            self is not { } own || own.SceneKey != peer.SceneKey)
            return Answer(session, InviteRequest, sequence, NotThere);
        if (peer.CharacterId == session.CharacterId)
            return Answer(session, InviteRequest, sequence, NotWithThat);
        // A block in either direction between the two characters.
        if (Friends.Blocks)
        {
            bool blocked;
            try
            {
                blocked = FriendBlocks.IsBlockedEither(repository, new FriendKey(session.AccountId, session.CharacterId),
                    new FriendKey(peer.AccountId, peer.CharacterId));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Fault($"party: Game[{session.ConnectionId}] 0601: the block list is not read ({exception.GetType().Name}).");
                return Answer(session, InviteRequest, sequence, Unable);
            }
            if (blocked)
                return Answer(session, InviteRequest, sequence, NotWithThat);
        }
        // testing.communicationSettings retail: a target whose Contact does not take the inviter is not told; 0xFFFF11AB, as for one that
        // cannot respond.
        if (CommunicationSettings.On && !CommunicationSettings.Accepts(peer.CharacterId, session.CharacterId))
            return Answer(session, InviteRequest, sequence, CannotRespond);
        if (targetSession.PendingSceneKey != 0 || ArenaRoomRegistry.TryFind(targetSession, out _, out _))
            return Answer(session, InviteRequest, sequence, CannotRespond);
        // A friend request of the same pair still open: the target's client takes a request out of its list by the body alone, so the end
        // of one would end the other.
        if (Friends.On && FriendRequests.IsAsking(session.ConnectionId, peer.ConnectionId))
            return Answer(session, InviteRequest, sequence, OwnRequestOpen);
        var reader = PeerRecords.Reader(repository);
        Domain.Character? inviterCharacter, targetCharacter;
        try
        {
            inviterCharacter = reader.GetCharacter(session.AccountId, session.CharacterId);
            targetCharacter = reader.GetCharacter(peer.AccountId, peer.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fault($"party: Game[{session.ConnectionId}] 0601: the characters are not read ({exception.GetType().Name}).");
            return Answer(session, InviteRequest, sequence, Unable);
        }
        if (inviterCharacter is null)
            return Answer(session, InviteRequest, sequence, Unable);
        if (targetCharacter is null)
            return Answer(session, InviteRequest, sequence, NotThere);
        var inviter = SideOf(session.ConnectionId, own.EntityId, inviterCharacter) with { Message = CommunicationSettings.InviteMessageOf(session.CharacterId) };
        var target = SideOf(peer.ConnectionId, body, targetCharacter);
        var code = PartyRegistry.TryInvite(inviter, target);
        if (code == 0)
            Note($"party: Game[{session.ConnectionId}] invite to Game[{peer.ConnectionId}].");
        return code == 0 ? GameProtocolResult.One(PartyWire.BuildResult(sequence, 0)) : Answer(session, InviteRequest, sequence, code);
    }

    private static PartyRegistry.Side SideOf(long connection, int body, Domain.Character character)
    {
        var (name, origin) = TownChat.LineOf(character);
        return new PartyRegistry.Side(connection, character.AccountId, character.Id, body, PartyWire.Bare(name), origin,
            CityForceRecords.CampOf(character.Force));
    }

    /// <summary>0602 Yes: 0A04 [seq][0] and 6B03 in one answer when the target joined; the code otherwise.</summary>
    private static GameProtocolResult Accept(GameSessionContext session, int sequence, int id)
    {
        var joining = PartyRegistry.Accept(session.ConnectionId, id);
        if (joining.Code != 0)
            return Answer(session, AcceptRequest, sequence, joining.Code);
        Note($"party: Game[{session.ConnectionId}] joined the party of Game[{joining.Invite!.Inviter.Connection}] ({joining.Others.Count + 1} members).");
        return new GameProtocolResult([PartyDelivery.RosterFrame(session.ConnectionId, PartyWire.BuildResult(sequence, 0),
            PartyWire.BuildRoster(joining.Others, joining.LeaderIndex))]);
    }

    /// <summary>0603 No: 0A04 [seq][0] always; the invitation, if open, ends with 6B04 to its inviter.</summary>
    private static GameProtocolResult Decline(GameSessionContext session, int sequence, int id)
    {
        if (PartyRegistry.Decline(session.ConnectionId, id) is { } invite)
            Note($"party: Game[{session.ConnectionId}] declined the invitation of Game[{invite.Inviter.Connection}].");
        return GameProtocolResult.One(PartyWire.BuildResult(sequence, 0));
    }

    /// <summary>
    /// 0604: 0A04 [seq][0] always; the invitation to that body, if open, ends with 6B05 (1, or 0xFFFF11B2) to its target.
    /// </summary>
    private static GameProtocolResult Retract(GameSessionContext session, int sequence, int targetBody, int reason)
    {
        if (PartyRegistry.Retract(session.ConnectionId, targetBody, reason == TooFar ? TooFar : Retracted) is { } invite)
            Note($"party: Game[{session.ConnectionId}] withdrew the invitation to Game[{invite.Target.Connection}] (reason 0x{reason:X8}).");
        else
            Note($"party: Game[{session.ConnectionId}] 0604 with no open invitation (reason 0x{reason:X8}).");
        return GameProtocolResult.One(PartyWire.BuildResult(sequence, 0));
    }

    private static GameProtocolResult Answer(GameSessionContext session, ushort opcode, int sequence, int code)
    {
        Note(code == 0
            ? $"party: Game[{session.ConnectionId}] 0x{opcode:X4} done."
            : $"party: Game[{session.ConnectionId}] 0x{opcode:X4} refused with 0x{code:X8}.");
        // A negative code with sequence 0 would end any running task of the client.
        return GameProtocolResult.One(PartyWire.BuildResult(sequence, sequence == 0 ? 0 : code));
    }

    internal static void Closed(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        PartyDelivery.Forget(session.ConnectionId);
        var (invites, lost) = PartyRegistry.Closed(session.ConnectionId, session.CharacterId);
        if (invites > 0 || lost)
            Note($"party: Game[{session.ConnectionId}] closed ({invites} invitation(s) ended{(lost ? ", its link lost" : "")}).");
    }

    /// <summary>The line of one sweep of the deadlines (the registry's timer).</summary>
    internal static void Expired(PartyRegistry.Swept swept)
    {
        if (swept.Invites > 0 || swept.Members > 0)
            Note($"party: {swept.Invites} invitation(s) past {PartyRegistry.InviteDeadline.TotalSeconds:0} s closed, " +
                 $"{swept.Members} member(s) past {PartyRegistry.LinkGrace.TotalMinutes:0} min without a link removed.");
    }

    /// <summary>One line of a finished request, outside every lock of the party.</summary>
    private static void Note(string line)
    {
        LineProbe?.Invoke();
        ConsoleLog.Info(line);
    }

    private static void Fault(string line)
    {
        LineProbe?.Invoke();
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }
}
