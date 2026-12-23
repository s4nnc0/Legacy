using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The friend list of the JSON storage (<see cref="FriendStore"/>).</summary>
public sealed partial class JsonGameRepository
{
    private sealed record FriendRecord(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, int FriendAccountId,
        int FriendCharacterId, DateTimeOffset FriendCreatedAt, bool Blocked, DateTimeOffset CreatedAt);

    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<FriendRecord>? Friends { get; set; }
    }

    internal IReadOnlyList<FriendEntry> FriendsOf(FriendKey key)
    {
        lock (_gate)
        {
            var owner = StoredCharacter(key);
            if (owner is null || _state.Friends is not { } records)
                return [];
            var characters = CharacterIndex();
            var rows = new List<FriendEntry>();
            foreach (var record in records)
            {
                if (record is null || record.Blocked || !Owns(record, owner) || !Live(record, characters))
                    continue;
                var friend = characters[record.FriendCharacterId];
                rows.Add(new FriendEntry(friend.AccountId, friend.Id, friend.Name, friend.Origin, record.CreatedAt));
            }
            return rows;
        }
    }

    internal FriendOutcome Befriend(FriendKey asker, FriendKey target, int limit)
    {
        FriendStore.Check(asker, target.CharacterId);
        lock (_gate)
        {
            var a = StoredCharacter(asker);
            var b = StoredCharacter(target);
            if (a is null || b is null)
                return FriendOutcome.UnknownCharacter;
            var characters = CharacterIndex();
            var live = (_state.Friends ?? []).Where(record => record is not null && Live(record, characters)).ToList();
            bool Row(Character from, Character to, bool blocked) => live.Any(record => Owns(record, from) &&
                record.FriendCharacterId == to.Id && record.Blocked == blocked);
            int Count(Character of) => live.Count(record => Owns(record, of) && !record.Blocked);
            if (Row(a, b, true) || Row(b, a, true))
                return FriendOutcome.Blocked;
            var ab = Row(a, b, false);
            var ba = Row(b, a, false);
            if (ab && ba)
                return FriendOutcome.AlreadyFriends;
            if (!ab && Count(a) >= limit)
                return FriendOutcome.AskerFull;
            if (!ba && Count(b) >= limit)
                return FriendOutcome.TargetFull;
            var now = DateTimeOffset.UtcNow;
            if (!ab)
                live.Add(new FriendRecord(a.AccountId, a.Id, a.CreatedAt, b.AccountId, b.Id, b.CreatedAt, false, now));
            if (!ba)
                live.Add(new FriendRecord(b.AccountId, b.Id, b.CreatedAt, a.AccountId, a.Id, a.CreatedAt, false, now));
            WriteFriends(live);
            return FriendOutcome.Applied;
        }
    }

    internal FriendOutcome Unfriend(FriendKey key, int friendCharacterId)
    {
        FriendStore.Check(key, friendCharacterId);
        lock (_gate)
        {
            var owner = StoredCharacter(key);
            if (owner is null)
                return FriendOutcome.UnknownCharacter;
            var characters = CharacterIndex();
            var live = (_state.Friends ?? []).Where(record => record is not null && Live(record, characters)).ToList();
            var removed = live.RemoveAll(record => !record.Blocked &&
                (Owns(record, owner) && record.FriendCharacterId == friendCharacterId ||
                 record.CharacterId == friendCharacterId && record.FriendCharacterId == owner.Id && record.FriendCreatedAt == owner.CreatedAt));
            if (removed == 0)
                return FriendOutcome.NotFriends;
            WriteFriends(live);
            return FriendOutcome.Applied;
        }
    }

    /// <summary>The stored character of <paramref name="key"/> (account and id), or null.</summary>
    private Character? StoredCharacter(FriendKey key) =>
        _state.Characters.FirstOrDefault(item => item.AccountId == key.AccountId && item.Id == key.CharacterId);

    private Dictionary<int, Character> CharacterIndex()
    {
        var index = new Dictionary<int, Character>(_state.Characters.Count);
        foreach (var character in _state.Characters)
            index.TryAdd(character.Id, character);
        return index;
    }

    private static bool Owns(FriendRecord record, Character owner) =>
        record.AccountId == owner.AccountId && record.CharacterId == owner.Id && record.CharacterCreatedAt == owner.CreatedAt;

    /// <summary>Both characters of the record are the ones it was written for.</summary>
    private static bool Live(FriendRecord record, Dictionary<int, Character> characters) =>
        characters.TryGetValue(record.CharacterId, out var owner) && Owns(record, owner) &&
        characters.TryGetValue(record.FriendCharacterId, out var friend) && friend.AccountId == record.FriendAccountId &&
        friend.CreatedAt == record.FriendCreatedAt;

    /// <summary>Writes the list (the live records only), putting the previous list back when the save fails.</summary>
    private void WriteFriends(List<FriendRecord> records)
    {
        var previous = _state.Friends;
        // The Sharing of a friend record ends with it (JsonGameRepository.FriendSharing.cs); null while no list was ever opened.
        var shares = _state.FriendSharing;
        try
        {
            _state.Friends = records;
            _state.FriendSharing = SharesWithin(records);
            Save();
        }
        catch
        {
            _state.Friends = previous;
            _state.FriendSharing = shares;
            throw;
        }
    }
}
