using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The Communication Settings and the Sharing of the friend list through the layer, as the friend list.</summary>
public sealed partial class PersistenceGateway
{
    internal CommunicationValues? CommunicationSettingsOf(FriendKey key) => CommunicationSettingsStore.Of(_inner, key);

    internal CommunicationSettingsOutcome SaveCommunicationSettings(FriendKey key, CommunicationValues values)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(nameof(SaveCommunicationSettings), key.CharacterId, () => CommunicationSettingsStore.Save(_inner, key, values));
    }

    internal IReadOnlyList<int> FriendSharesOf(FriendKey key) => FriendStore.SharesOf(_inner, key);

    internal (FriendListAccess Access, IReadOnlyList<FriendEntry> Rows) SharedFriendList(FriendKey viewer, int friendCharacterId) =>
        FriendStore.SharedList(_inner, viewer, friendCharacterId);

    internal FriendSharingOutcome ShareFriends(FriendKey key, int friendCharacterId, bool open)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(nameof(ShareFriends), key.CharacterId, () => FriendStore.Share(_inner, key, friendCharacterId, open));
    }
}
