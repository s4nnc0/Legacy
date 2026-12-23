using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The friendship of a pair while testing.friendBlocks is off.</summary>
internal static partial class FriendStore
{
    public static (FriendOutcome Outcome, int Cleared) BefriendClearingBlocks(IGameRepository repository, FriendKey asker, FriendKey target, int limit)
    {
        Check(asker, target.CharacterId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (repository is not PersistenceGateway) Enter(nameof(BefriendClearingBlocks));
        return repository switch
        {
            PersistenceGateway gateway => gateway.BefriendClearingBlocks(asker, target, limit),
            JsonGameRepository json => json.BefriendClearingBlocks(asker, target, limit),
            PostgresGameRepository postgres => postgres.BefriendClearingBlocks(asker, target, limit),
            _ => (FriendOutcome.Unsupported, 0),
        };
    }
}
