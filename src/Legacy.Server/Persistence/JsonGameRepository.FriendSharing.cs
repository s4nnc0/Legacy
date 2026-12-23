using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// The Sharing of the friend list in the JSON storage (<see cref="FriendStore.Share"/>): one record per friend the list is open to, keyed
/// by both characters' creation times.
/// </summary>
public sealed partial class JsonGameRepository
{
    private sealed record FriendShareRecord(int CharacterId, DateTimeOffset CharacterCreatedAt, int FriendCharacterId, DateTimeOffset FriendCreatedAt);

    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<FriendShareRecord>? FriendSharing { get; set; }
    }

    internal IReadOnlyList<int> FriendSharesOf(FriendKey key)
    {
        lock (_gate)
        {
            if (_state.FriendSharing is not { } shares || StoredCharacter(key) is not { } owner)
                return [];
            var friends = FriendRowsOf(owner);
            return [.. shares.Where(share => share is not null && friends.Any(row => Shares(share, row))).Select(share => share.FriendCharacterId).Distinct()];
        }
    }

    internal FriendSharingOutcome ShareFriends(FriendKey key, int friendCharacterId, bool open)
    {
        FriendStore.Check(key, friendCharacterId);
        lock (_gate)
        {
            if (StoredCharacter(key) is not { } owner || FriendRowsOf(owner).FirstOrDefault(row => row.FriendCharacterId == friendCharacterId) is not { } friend)
                return FriendSharingOutcome.NotFriends;
            var previous = _state.FriendSharing;
            if ((previous?.Any(share => share is not null && Shares(share, friend)) ?? false) == open)
                return FriendSharingOutcome.Unchanged;
            try
            {
                var shares = (previous ?? []).Where(share => share is not null &&
                    !(share.CharacterId == owner.Id && share.FriendCharacterId == friendCharacterId)).ToList();
                if (open)
                    shares.Add(new FriendShareRecord(friend.CharacterId, friend.CharacterCreatedAt, friend.FriendCharacterId, friend.FriendCreatedAt));
                _state.FriendSharing = shares;
                Save();
            }
            catch
            {
                _state.FriendSharing = previous;
                throw;
            }
            return FriendSharingOutcome.Applied;
        }
    }

    internal (FriendListAccess Access, IReadOnlyList<FriendEntry> Rows) SharedFriendList(FriendKey viewer, int friendCharacterId)
    {
        FriendStore.Check(viewer, friendCharacterId);
        lock (_gate)
        {
            if (StoredCharacter(viewer) is not { } own || FriendRowsOf(own).FirstOrDefault(row => row.FriendCharacterId == friendCharacterId) is not { } mine)
                return (FriendListAccess.NotFriends, []);
            var friend = new FriendKey(mine.FriendAccountId, mine.FriendCharacterId);
            // The friend's own row towards the viewer carries the friend's share, not the viewer's.
            return StoredCharacter(friend) is { } owner && FriendRowsOf(owner).FirstOrDefault(row => row.FriendCharacterId == own.Id) is { } theirs &&
                (_state.FriendSharing?.Any(share => share is not null && Shares(share, theirs)) ?? false)
                ? (FriendListAccess.Open, FriendsOf(friend))
                : (FriendListAccess.Closed, []);
        }
    }

    /// <summary>The friend records of a character whose friend is stored (no block among them).</summary>
    private List<FriendRecord> FriendRowsOf(Character owner)
    {
        if (_state.Friends is not { } records)
            return [];
        var characters = CharacterIndex();
        return [.. records.Where(record => record is { Blocked: false } && Owns(record, owner) && Live(record, characters))];
    }

    private static bool Shares(FriendShareRecord share, FriendRecord row) => !row.Blocked &&
        share.CharacterId == row.CharacterId && share.CharacterCreatedAt == row.CharacterCreatedAt &&
        share.FriendCharacterId == row.FriendCharacterId && share.FriendCreatedAt == row.FriendCreatedAt;

    /// <summary>
    /// The shares that still have their friend record among <paramref name="friends"/>, for the save that writes those; null stays null.
    /// </summary>
    private List<FriendShareRecord>? SharesWithin(List<FriendRecord> friends)
    {
        if (_state.FriendSharing is not { } shares)
            return null;
        var rows = friends.Where(row => !row.Blocked).Select(row => (row.CharacterId, row.CharacterCreatedAt, row.FriendCharacterId, row.FriendCreatedAt)).ToHashSet();
        return [.. shares.Where(share => share is not null &&
            rows.Contains((share.CharacterId, share.CharacterCreatedAt, share.FriendCharacterId, share.FriendCreatedAt)))];
    }
}
