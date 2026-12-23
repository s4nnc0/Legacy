namespace Legacy.Server.Persistence.Gateway;

/// <summary>The friend list through the layer (<see cref="FriendStore"/>).</summary>
public sealed partial class PersistenceGateway
{
    internal bool HoldsFriends => FriendStore.Supports(_inner);

    internal IReadOnlyList<FriendEntry> FriendsOf(FriendKey key) => FriendStore.Of(_inner, key);

    internal FriendOutcome Befriend(FriendKey asker, FriendKey target, int limit)
    {
        Admit();
        using var request = Barrier(asker.CharacterId);
        return Trade(nameof(Befriend), asker.CharacterId, () => FriendStore.Befriend(_inner, asker, target, limit));
    }

    internal FriendOutcome Unfriend(FriendKey key, int friendCharacterId)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(nameof(Unfriend), key.CharacterId, () => FriendStore.Unfriend(_inner, key, friendCharacterId));
    }
}
