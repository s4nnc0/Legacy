using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository
{
    internal (FriendOutcome Outcome, int Cleared) BefriendClearingBlocks(FriendKey asker, FriendKey target, int limit)
    {
        FriendStore.Check(asker, target.CharacterId);
        lock (_gate)
        {
            var a = StoredCharacter(asker);
            var b = StoredCharacter(target);
            if (a is null || b is null)
                return (FriendOutcome.UnknownCharacter, 0);
            var characters = CharacterIndex();
            var live = (_state.Friends ?? []).Where(record => record is not null && Live(record, characters)).ToList();
            bool Friend(Character from, Character to) => live.Any(record => Owns(record, from) && record.FriendCharacterId == to.Id && !record.Blocked);
            int Count(Character of) => live.Count(record => Owns(record, of) && !record.Blocked);
            var ab = Friend(a, b);
            var ba = Friend(b, a);
            if (ab && ba)
                return (FriendOutcome.AlreadyFriends, 0);
            if (!ab && Count(a) >= limit)
                return (FriendOutcome.AskerFull, 0);
            if (!ba && Count(b) >= limit)
                return (FriendOutcome.TargetFull, 0);
            var cleared = live.RemoveAll(record => record.Blocked &&
                (Owns(record, a) && record.FriendCharacterId == b.Id || Owns(record, b) && record.FriendCharacterId == a.Id));
            var now = DateTimeOffset.UtcNow;
            if (!ab)
                live.Add(new FriendRecord(a.AccountId, a.Id, a.CreatedAt, b.AccountId, b.Id, b.CreatedAt, false, now));
            if (!ba)
                live.Add(new FriendRecord(b.AccountId, b.Id, b.CreatedAt, a.AccountId, a.Id, a.CreatedAt, false, now));
            WriteFriends(live);
            return (FriendOutcome.Applied, cleared);
        }
    }
}
