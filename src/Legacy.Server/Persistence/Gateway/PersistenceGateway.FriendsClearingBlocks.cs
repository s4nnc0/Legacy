namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal (FriendOutcome Outcome, int Cleared) BefriendClearingBlocks(FriendKey asker, FriendKey target, int limit)
    {
        Admit();
        using var request = Barrier(asker.CharacterId);
        return Trade(nameof(BefriendClearingBlocks), asker.CharacterId, () => FriendStore.BefriendClearingBlocks(_inner, asker, target, limit));
    }
}
