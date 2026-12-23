using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>Befriend and its answers (<see cref="FriendRequests"/> keeps the requests).</summary>
public static partial class Friends
{
    private static GameProtocolResult Befriend(GameSessionContext session, int sequence, int body, IGameRepository repository)
    {
        if (ScenePresence.PeerInScene(session, body, out var targetSession, out var self) is not { } peer || targetSession is null ||
            self is not { } own || own.SceneKey != peer.SceneKey)
            return Refuse(session, BefriendRequest, sequence, NotFound);
        if (peer.CharacterId == session.CharacterId)
            return Refuse(session, BefriendRequest, sequence, NotWithThat);
        if (targetSession.PendingSceneKey != 0 || ArenaRoomRegistry.TryFind(targetSession, out _, out _))
            return Refuse(session, BefriendRequest, sequence, CannotRespond);
        var supported = FriendStore.Supports(repository);
        var asker = Key(session);
        var target = new FriendKey(peer.AccountId, peer.CharacterId);
        int ownCount = 0, theirs = 0;
        if (supported)
        {
            IReadOnlyList<FriendEntry> mine, others;
            try
            {
                // A block in either direction.
                if (Blocks && FriendBlocks.IsBlockedEither(repository, asker, target))
                    return Refuse(session, BefriendRequest, sequence, NotWithThat);
                mine = FriendStore.Of(repository, asker);
                others = FriendStore.Of(repository, target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Fault($"friends: Game[{session.ConnectionId}] 0404: the friend lists are not read ({exception.GetType().Name}).");
                return Refuse(session, BefriendRequest, sequence, Unable);
            }
            if (mine.Any(friend => friend.CharacterId == target.CharacterId))
                return Refuse(session, BefriendRequest, sequence, AlreadyFriends);
            ownCount = mine.Count;
            theirs = others.Count;
        }
        // testing.communicationSettings retail: a target whose Contact does not take the asker is not told; 0xFFFF11AB, as for one that
        // cannot respond.
        if (CommunicationSettings.On && !CommunicationSettings.Accepts(target.CharacterId, asker.CharacterId))
            return Refuse(session, BefriendRequest, sequence, CannotRespond);
        if (ownCount + FriendRequests.Pending(session.ConnectionId) >= FriendStore.Limit)
            return Refuse(session, BefriendRequest, sequence, OwnFull, FriendStore.Limit);
        if (theirs + FriendRequests.Pending(peer.ConnectionId) >= FriendStore.Limit)
            return Refuse(session, BefriendRequest, sequence, TargetFull, FriendStore.Limit);
        if (CodeOf(FriendRequests.Check(session.ConnectionId, peer.ConnectionId)) is { } busy)
            return Refuse(session, BefriendRequest, sequence, busy);
        // A party invitation of the same pair still open: the target's client takes a request out of its list by the body alone, so the end
        // of one would end the other.
        if (Party.On && PartyRegistry.IsInviting(session.ConnectionId, peer.ConnectionId))
            return Refuse(session, BefriendRequest, sequence, OwnRequestOpen);
        if (!supported)
            return Refuse(session, BefriendRequest, sequence, Unable);
        var reader = PeerRecords.Reader(repository);
        var askerCharacter = reader.GetCharacter(session.AccountId, session.CharacterId);
        var targetCharacter = reader.GetCharacter(peer.AccountId, peer.CharacterId);
        if (askerCharacter is null)
            return Refuse(session, BefriendRequest, sequence, Unable);
        if (targetCharacter is null)
            return Refuse(session, BefriendRequest, sequence, NotFound);
        var asking = SideOf(session.ConnectionId, asker, own.EntityId, askerCharacter);
        var asked = SideOf(peer.ConnectionId, target, body, targetCharacter);
        if (CodeOf(FriendRequests.TryOpen(asking, asked, out _)) is { } taken)
            return Refuse(session, BefriendRequest, sequence, taken);
        Push(peer.ConnectionId, FriendsWire.BuildRequested(asking.Body, asking.Name, asking.Origin, CommunicationSettings.FriendMessageOf(asker.CharacterId)));
        Note($"friends: Game[{session.ConnectionId}] befriend request to Game[{peer.ConnectionId}].");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, 0));
    }

    private static FriendRequests.Side SideOf(long connection, FriendKey key, int body, Character character)
    {
        var (name, origin) = FriendsWire.Named(character);
        return new FriendRequests.Side(connection, key, body, name, origin);
    }

    private static int? CodeOf(FriendRequests.Refusal refusal) => refusal switch
    {
        FriendRequests.Refusal.AskerBusy => OwnRequestOpen,
        FriendRequests.Refusal.TargetReplying => TargetReplying,
        FriendRequests.Refusal.TargetAsking => TargetAsking,
        _ => null,
    };

    /// <summary>0405 Yes from the target of a request of the body <paramref name="id"/>.</summary>
    private static GameProtocolResult Accept(GameSessionContext session, int sequence, int id, IGameRepository repository)
    {
        if (FriendRequests.TakeForReply(session.ConnectionId, id) is not { } request)
            return Refuse(session, AcceptRequest, sequence, CannotRespond);
        FriendOutcome outcome;
        var cleared = 0;
        try
        {
            if (!Blocks) (outcome, cleared) = FriendStore.BefriendClearingBlocks(repository, request.Asker.Key, request.Target.Key, FriendStore.Limit); else
            outcome = FriendStore.Befriend(repository, request.Asker.Key, request.Target.Key, FriendStore.Limit);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 0405: the friend list is not written ({exception.GetType().Name}).");
            outcome = FriendOutcome.Unsupported;
        }
        if (outcome is FriendOutcome.Applied or FriendOutcome.AlreadyFriends)
        {
            // The rows of the pair changed: neither character's blocks are held any longer.
            FriendBlocks.Invalidate(request.Asker.Key.CharacterId, request.Target.Key.CharacterId);
            CommunicationSettings.FriendsChanged(request.Asker.Key.CharacterId, request.Target.Key.CharacterId, friends: true);
            if (cleared > 0) Note($"friends: Game[{session.ConnectionId}] 0405: {cleared} block(s) stored between the two characters removed with the friendship (testing.friendBlocks off).");
            Push(request.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Accepted, request.Target.Body, request.Target.Name, request.Target.Origin));
            Note($"friends: Game[{session.ConnectionId}] befriend accepted from Game[{request.Asker.Connection}] (2 rows).");
            return GameProtocolResult.One(FriendsWire.BuildAdded(sequence, request.Asker.Body));
        }
        Push(request.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Refused, request.Target.Body, request.Target.Name, request.Target.Origin));
        return outcome switch
        {
            FriendOutcome.TargetFull => Refuse(session, AcceptRequest, sequence, OwnFull, FriendStore.Limit),
            FriendOutcome.AskerFull => Refuse(session, AcceptRequest, sequence, TargetFull, FriendStore.Limit),
            FriendOutcome.Blocked => Refuse(session, AcceptRequest, sequence, NotWithThat),
            _ => Refuse(session, AcceptRequest, sequence, Unable),
        };
    }

    /// <summary>0406 No: 0402 [seq][0] to the target always, 6903 to the asker of the request.</summary>
    private static GameProtocolResult Decline(GameSessionContext session, int sequence, int id)
    {
        if (FriendRequests.TakeForReply(session.ConnectionId, id) is { } request)
        {
            Push(request.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Refused, request.Target.Body, request.Target.Name, request.Target.Origin));
            Note($"friends: Game[{session.ConnectionId}] befriend declined from Game[{request.Asker.Connection}].");
        }
        return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Done, sequence, 0));
    }

    /// <summary>0407: the request to that body, if open, ends and its target gets 6904 with the code (1 or 0xFFFF11B2).</summary>
    private static GameProtocolResult Retract(GameSessionContext session, int sequence, int targetBody, int code)
    {
        var withdrawn = code == TooFar ? TooFar : Retracted;
        if (FriendRequests.TakeForRetraction(session.ConnectionId, targetBody) is { } request)
        {
            Push(request.Target.Connection, FriendsWire.BuildWithdrawn(request.Asker.Body, withdrawn));
            Note($"friends: Game[{session.ConnectionId}] befriend withdrawn from Game[{request.Target.Connection}] (code 0x{code:X8}).");
        }
        else
            Note($"friends: Game[{session.ConnectionId}] 0407 with no open request (code 0x{code:X8}).");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, withdrawn == TooFar ? TooFar : 0));
    }

    internal static void Closed(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        // The character's blocks are no longer held; another connection of the same character reads them again at its next line.
        FriendBlocks.Forget(session.CharacterId);
        var (asked, targeted) = FriendRequests.Closed(session.ConnectionId);
        if (asked is not null)
            Push(asked.Target.Connection, FriendsWire.BuildWithdrawn(asked.Asker.Body, ConnectionLost));
        if (targeted is not null)
            Push(targeted.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Refused, targeted.Target.Body, targeted.Target.Name, targeted.Target.Origin));
        if (asked is not null || targeted is not null)
            Note($"friends: Game[{session.ConnectionId}] closed with {(asked is null ? 0 : 1) + (targeted is null ? 0 : 1)} request(s) open.");
    }

    /// <summary>The requests past their deadline: 6903 to each asker (task 56 ends) and 6904 [id][1] to each target.</summary>
    internal static void CloseExpired(IReadOnlyList<FriendRequests.Request> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        foreach (var request in requests)
        {
            Push(request.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Refused, request.Target.Body, request.Target.Name, request.Target.Origin));
            Push(request.Target.Connection, FriendsWire.BuildWithdrawn(request.Asker.Body, Retracted));
        }
        if (requests.Count > 0)
            Note($"friends: {requests.Count} befriend request(s) past {FriendRequests.Deadline.TotalSeconds:0} s closed.");
    }
}
