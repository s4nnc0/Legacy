namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IHouseIntroductionRepository
{
    private sealed record HouseIntroductionCompletion(
        int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, DateTimeOffset CompletedAt);

    private sealed partial class State
    {
        public List<HouseIntroductionCompletion>? HouseIntroductionCompletions { get; set; }
    }

    public bool IsHouseIntroductionCompleted(int accountId, int characterId)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item =>
                item.AccountId == accountId && item.Id == characterId);
            return character is not null && (character.FirstBattleCompleted ||
                _state.HouseIntroductionCompletions?.Any(item => item is not null &&
                    item.AccountId == accountId && item.CharacterId == characterId &&
                    item.CharacterCreatedAt == character.CreatedAt) == true);
        }
    }

    /// <summary>Records an owned character's completed introduction in the same locked snapshot as inventory and character data.</summary>
    public bool TryCompleteHouseIntroduction(int accountId, int characterId, DateTimeOffset characterCreatedAt)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item =>
                item.AccountId == accountId && item.Id == characterId && item.CreatedAt == characterCreatedAt);
            if (character is null) return false;
            if (IsHouseIntroductionCompleted(accountId, characterId)) return true;

            var previous = _state.HouseIntroductionCompletions;
            _state.HouseIntroductionCompletions = (previous ?? [])
                .Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).ToList();
            _state.HouseIntroductionCompletions.Add(new(accountId, characterId, characterCreatedAt, DateTimeOffset.UtcNow));
            try { Save(); }
            catch
            {
                _state.HouseIntroductionCompletions = previous;
                throw;
            }
            return true;
        }
    }
}
