namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : ICampaignRecordRepository
{
    private sealed partial class State
    {
        public List<CampaignRecord>? CampaignRecords { get; set; }
    }

    public CampaignRecord? GetCampaignRecord(int accountId, int characterId)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            return character is null ? null : _state.CampaignRecords?.FirstOrDefault(item => item is not null &&
                item.AccountId == accountId && item.CharacterId == characterId &&
                item.CharacterCreatedAt == character.CreatedAt);
        }
    }

    private bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit, out SpiritGrant? grant)
    {
        grant = null;
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            if (character is null)
                return false;
            var previous = _state.CampaignRecords;
            var current = GetCampaignRecord(accountId, characterId) ??
                new CampaignRecord(accountId, characterId, character.CreatedAt, 0, 0, 0, 0, 0, 0, 0, 0, 0, long.MinValue);
            if (current.LastBattleKey == battleKey)
                return false;
            var updated = current with
            {
                Sorties = current.Sorties + 1,
                Victories = current.Victories + (victory ? 1 : 0),
                Defeats = current.Defeats + (defeat ? 1 : 0),
                Knockouts = current.Knockouts + knockouts,
                BasesCaptured = current.BasesCaptured + basesCaptured,
                OfficersDefeated = current.OfficersDefeated + officersDefeated,
                FlaskUpgrades = current.FlaskUpgrades + flaskUpgrades,
                Honor = current.Honor + honor,
                PlaySeconds = current.PlaySeconds + (int)Math.Max(0, elapsed.TotalSeconds),
                LastBattleKey = battleKey,
            };
            var (economies, economyRevision) = (_state.CharacterEconomies, _state.EconomyRevision);
            try
            {
                _state.CampaignRecords = (previous ?? []).Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).ToList();
                _state.CampaignRecords.Add(updated);
                if (spirit != 0) grant = GrantSpiritLocked(character, spirit);
                Save();
            }
            catch
            {
                _state.CampaignRecords = previous;
                (_state.CharacterEconomies, _state.EconomyRevision) = (economies, economyRevision);
                throw;
            }
            return true;
        }
    }
}
