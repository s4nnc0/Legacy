using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>Sharing (task 13) and View (task 10) of the Friend List under <see cref="Shares"/>.</summary>
public static partial class Friends
{
    /// <summary>The View requests a connection may make at once, given back over <see cref="ViewMilliseconds"/>.</summary>
    internal const int ViewsAtOnce = 5, ViewMilliseconds = 5000;

    /// <summary>040A / 040D: the id is not one of the asker's friends (0x70100).</summary>
    internal const int NoFriendOfYours = -118;

    private static readonly SessionAllowance Views = new(ViewsAtOnce, ViewMilliseconds);

    /// <summary>Whether Sharing and View are served: testing.friendSharing under testing.friends retail.</summary>
    public static bool Shares => On && FriendSharing.On;

    private static GameProtocolResult Share(GameSessionContext session, int sequence, int id, byte open, IGameRepository repository)
    {
        GameProtocolResult Answer(int result, string what)
        {
            Note($"friends: Game[{session.ConnectionId}] 040A {what}.");
            return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Sharing, sequence, result));
        }
        if (open > 1)
            return Answer(Unable, "with a flag the client does not send");
        if (!SocialId.TryCharacter(id, out var friend) || friend == session.CharacterId)
            return Answer(NoFriendOfYours, "of an id that is no friend");
        FriendSharingOutcome outcome;
        try
        {
            outcome = FriendStore.Share(repository, Key(session), friend, open == 1);
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            Fault($"friends: Game[{session.ConnectionId}] 040A: the share is not written ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.Sharing, sequence, Unable));
        }
        return outcome switch
        {
            FriendSharingOutcome.Applied or FriendSharingOutcome.Unchanged => Answer(0, open == 1 ? "list opened for a friend" : "list closed for a friend"),
            FriendSharingOutcome.NotFriends => Answer(NoFriendOfYours, "of an id that is no friend"),
            _ => Answer(Unable, "without a friend storage"),
        };
    }

    private static GameProtocolResult View(GameSessionContext session, int sequence, int id, IGameRepository repository)
    {
        GameProtocolResult Answer(int result, string what)
        {
            Note($"friends: Game[{session.ConnectionId}] 040D {what}.");
            return GameProtocolResult.One(FriendsWire.BuildAnswer(FriendsWire.View, sequence, result));
        }
        if (!Views.Admit(session, FriendRequests.Clock()))
            return Refuse(session, ViewRequest, sequence, Unable);
        if (!SocialId.TryCharacter(id, out var friend) || friend == session.CharacterId)
            return Answer(NoFriendOfYours, "of an id that is no friend");
        (FriendListAccess Access, IReadOnlyList<FriendEntry> Rows) shared;
        try
        {
            shared = FriendStore.SharedList(repository, Key(session), friend);
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            Fault($"friends: Game[{session.ConnectionId}] 040D: the friend list is not read ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendsWire.BuildResult(sequence, Unable));
        }
        if (shared.Access == FriendListAccess.NotFriends)
            return Answer(NoFriendOfYours, "of an id that is no friend");
        if (shared.Access != FriendListAccess.Open)
            return Answer(ListNotPublic, "of a list that is not open");
        var rows = shared.Rows.Take(FriendStore.Limit).Select(row => FriendsWire.RowOf(row.CharacterId, row.Name, row.Origin)).ToArray();
        Note($"friends: Game[{session.ConnectionId}] 040D a friend's list ({rows.Length} rows).");
        return GameProtocolResult.One(FriendsWire.BuildView(sequence, rows));
    }

    /// <summary>The friends the own list is open to, for the rows of 040C; none (every row Closed) when they cannot be read.</summary>
    private static HashSet<int> OpenTo(GameSessionContext session, IGameRepository repository)
    {
        try
        {
            return [.. FriendStore.SharesOf(repository, Key(session))];
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            Fault($"friends: Game[{session.ConnectionId}] 040C: the shares are not read ({exception.GetType().Name}); every row reads Closed.");
            return [];
        }
    }
}
