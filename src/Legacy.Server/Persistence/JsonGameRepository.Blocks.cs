using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The block list of the JSON storage (<see cref="FriendStore.Block"/>).</summary>
public sealed partial class JsonGameRepository
{
    internal IReadOnlyList<FriendEntry> BlocksOf(FriendKey key)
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
                if (record is null || !record.Blocked || !Owns(record, owner) || !Live(record, characters))
                    continue;
                var blocked = characters[record.FriendCharacterId];
                rows.Add(new FriendEntry(blocked.AccountId, blocked.Id, blocked.Name, blocked.Origin, record.CreatedAt));
            }
            return rows;
        }
    }

    internal IReadOnlyList<int> BlockersOf(FriendKey key)
    {
        lock (_gate)
        {
            var owner = StoredCharacter(key);
            if (owner is null || _state.Friends is not { } records)
                return [];
            var characters = CharacterIndex();
            var rows = new List<int>();
            foreach (var record in records)
                if (record is not null && record.Blocked && record.FriendCharacterId == owner.Id && record.FriendAccountId == owner.AccountId &&
                    record.FriendCreatedAt == owner.CreatedAt && Live(record, characters))
                    rows.Add(record.CharacterId);
            return rows;
        }
    }

    internal NamedCharacter? NamedCharacter(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            return character is null ? null : new NamedCharacter(character.AccountId, character.Id, character.Name, character.Origin);
        }
    }

    internal BlockOutcome Block(FriendKey key, FriendKey target, int limit)
    {
        FriendStore.Check(key, target.CharacterId);
        lock (_gate)
        {
            var a = StoredCharacter(key);
            var b = StoredCharacter(target);
            if (a is null || b is null)
                return BlockOutcome.UnknownCharacter;
            var characters = CharacterIndex();
            var live = (_state.Friends ?? []).Where(record => record is not null && Live(record, characters)).ToList();
            if (live.Any(record => record.Blocked && Owns(record, a) && record.FriendCharacterId == b.Id))
                return BlockOutcome.AlreadyBlocked;
            if (live.Count(record => record.Blocked && Owns(record, a)) >= limit)
                return BlockOutcome.Full;
            live.RemoveAll(record => !record.Blocked &&
                (Owns(record, a) && record.FriendCharacterId == b.Id || Owns(record, b) && record.FriendCharacterId == a.Id));
            live.Add(new FriendRecord(a.AccountId, a.Id, a.CreatedAt, b.AccountId, b.Id, b.CreatedAt, true, DateTimeOffset.UtcNow));
            WriteFriends(live);
            return BlockOutcome.Applied;
        }
    }

    internal BlockOutcome Unblock(FriendKey key, int blockedCharacterId)
    {
        FriendStore.Check(key, blockedCharacterId);
        lock (_gate)
        {
            var owner = StoredCharacter(key);
            if (owner is null)
                return BlockOutcome.UnknownCharacter;
            var characters = CharacterIndex();
            var live = (_state.Friends ?? []).Where(record => record is not null && Live(record, characters)).ToList();
            if (live.RemoveAll(record => record.Blocked && Owns(record, owner) && record.FriendCharacterId == blockedCharacterId) == 0)
                return BlockOutcome.NotBlocked;
            WriteFriends(live);
            return BlockOutcome.Applied;
        }
    }
}
