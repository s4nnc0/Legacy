using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of opening or closing the friend list for one friend.</summary>
public enum FriendSharingOutcome
{
    Applied,

    /// <summary>The list stands open or closed for that friend already; nothing was written.</summary>
    Unchanged,

    /// <summary>The other character is no friend (040A answers -118).</summary>
    NotFriends,

    /// <summary>The storage keeps no friends.</summary>
    Unsupported,
}

/// <summary>What a friend's list shows to the one who asks (040D).</summary>
public enum FriendListAccess
{
    /// <summary>The friend opened its list to the one who asks.</summary>
    Open,

    /// <summary>The friend did not.</summary>
    Closed,

    /// <summary>The two characters are not friends (-118).</summary>
    NotFriends,
}

/// <summary>The Sharing of the friend list: a character opens its list to one friend at a time.</summary>
internal static partial class FriendStore
{
    /// <summary>The friends <paramref name="character"/> opened its list to; none when the storage keeps none.</summary>
    public static IReadOnlyList<int> SharesOf(IGameRepository repository, FriendKey character)
    {
        if (repository is not PersistenceGateway) Enter(nameof(SharesOf));
        return repository switch
        {
            PersistenceGateway gateway => gateway.FriendSharesOf(character),
            JsonGameRepository json => json.FriendSharesOf(character),
            PostgresGameRepository postgres => postgres.FriendSharesOf(character),
            _ => [],
        };
    }

    public static FriendSharingOutcome Share(IGameRepository repository, FriendKey character, int friendCharacterId, bool open)
    {
        Check(character, friendCharacterId);
        if (repository is not PersistenceGateway) Enter(nameof(Share));
        return repository switch
        {
            PersistenceGateway gateway => gateway.ShareFriends(character, friendCharacterId, open),
            JsonGameRepository json => json.ShareFriends(character, friendCharacterId, open),
            PostgresGameRepository postgres => postgres.ShareFriends(character, friendCharacterId, open),
            _ => FriendSharingOutcome.Unsupported,
        };
    }

    public static (FriendListAccess Access, IReadOnlyList<FriendEntry> Rows) SharedList(IGameRepository repository, FriendKey viewer, int friendCharacterId)
    {
        Check(viewer, friendCharacterId);
        if (repository is not PersistenceGateway) Enter(nameof(SharedList));
        return repository switch
        {
            PersistenceGateway gateway => gateway.SharedFriendList(viewer, friendCharacterId),
            JsonGameRepository json => json.SharedFriendList(viewer, friendCharacterId),
            PostgresGameRepository postgres => postgres.SharedFriendList(viewer, friendCharacterId),
            _ => (FriendListAccess.NotFriends, []),
        };
    }
}
