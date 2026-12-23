namespace Legacy.Server.Persistence.Gateway;

/// <summary>
/// The block list through the layer (<see cref="FriendStore.Block"/>), as the friend list: the reads and the lookup by name go to the
/// storage.
/// </summary>
public sealed partial class PersistenceGateway
{
    internal IReadOnlyList<FriendEntry> BlocksOf(FriendKey key) => FriendStore.BlocksOf(_inner, key);

    internal IReadOnlyList<int> BlockersOf(FriendKey key) => FriendStore.BlockersOf(_inner, key);

    internal NamedCharacter? NamedCharacter(string name) => FriendStore.Named(_inner, name);

    internal BlockOutcome Block(FriendKey key, FriendKey target, int limit)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(nameof(Block), key.CharacterId, () => FriendStore.Block(_inner, key, target, limit));
    }

    internal BlockOutcome Unblock(FriendKey key, int blockedCharacterId)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(nameof(Unblock), key.CharacterId, () => FriendStore.Unblock(_inner, key, blockedCharacterId));
    }
}
