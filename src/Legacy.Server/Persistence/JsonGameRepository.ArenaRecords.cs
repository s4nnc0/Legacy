namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IArenaRecordRepository
{
    private sealed partial class State
    {
        public List<ArenaRecord>? ArenaRecords { get; set; }
        public List<ArenaMatchReceipt>? ArenaReceipts { get; set; }
    }

    public ArenaRecord? GetArenaRecord(int accountId, int characterId, byte mode = 16)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            return character is null ? null : _state.ArenaRecords?.FirstOrDefault(item => item is not null &&
                item.AccountId == accountId && item.CharacterId == characterId && item.CharacterCreatedAt == character.CreatedAt &&
                item.Mode == mode);
        }
    }

    public bool HasArenaReceipt(Guid matchId)
    {
        lock (_gate)
            return _state.ArenaReceipts?.Any(item => item is not null && item.MatchId == matchId) == true;
    }

    public bool RecordArenaMatch(ArenaMatchReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.MatchId == Guid.Empty || receipt.Participants.Count == 0 ||
            receipt.Participants.Select(item => item.CharacterId).Distinct().Count() != receipt.Participants.Count)
            throw new ArgumentException("An Arena receipt needs an id and distinct participants.", nameof(receipt));
        lock (_gate)
        {
            var previousRecords = _state.ArenaRecords;
            var previousReceipts = _state.ArenaReceipts;
            var previousProgress = _state.CharacterProgress;
            try
            {
                if (!RecordArenaMatchLocked(receipt))
                    return false;
                Save();
            }
            catch
            {
                _state.ArenaRecords = previousRecords;
                _state.ArenaReceipts = previousReceipts;
                _state.CharacterProgress = previousProgress;
                throw;
            }
            return true;
        }
    }

    /// <summary>Under <c>_gate</c>, without saving.</summary>
    private bool RecordArenaMatchLocked(ArenaMatchReceipt receipt)
    {
        if (_state.ArenaReceipts?.Any(item => item is not null && item.MatchId == receipt.MatchId) == true)
            return false;
        var records = (_state.ArenaRecords ?? []).Where(item => item is not null).ToList();
        foreach (var participant in receipt.Participants)
        {
            var character = _state.Characters.FirstOrDefault(item =>
                item.AccountId == participant.AccountId && item.Id == participant.CharacterId);
            if (character is null)
                continue;
            var index = records.FindIndex(item => item.AccountId == participant.AccountId &&
                item.CharacterId == participant.CharacterId && item.CharacterCreatedAt == character.CreatedAt &&
                item.Mode == receipt.Mode);
            var current = index >= 0 ? records[index] :
                new ArenaRecord(participant.AccountId, participant.CharacterId, character.CreatedAt, receipt.Mode,
                    0, 0, 0, 0, 0, 0, 0, 0);
            var updated = current with
            {
                Matches = current.Matches + 1,
                Victories = current.Victories + (participant.Victory ? 1 : 0),
                Defeats = current.Defeats + (participant.Defeat ? 1 : 0),
                Draws = current.Draws + (!participant.Victory && !participant.Defeat ? 1 : 0),
                Knockouts = current.Knockouts + participant.Knockouts,
                Withdrawals = current.Withdrawals + participant.Withdrawals,
                Honor = current.Honor + participant.Honor,
                PlaySeconds = current.PlaySeconds + Math.Max(0, receipt.ElapsedSeconds),
                TotalKnockouts = current.TotalKnockouts + (participant.TotalKnockouts ?? 0),
                Occupied = current.Occupied + (participant.Occupied ?? 0),
                Upgrades = current.Upgrades + (participant.Upgrades ?? 0),
            };
            // Records of a deleted character that shared the id are dropped with it.
            records.RemoveAll(item => item.AccountId == participant.AccountId && item.CharacterId == participant.CharacterId &&
                item.Mode == receipt.Mode);
            records.Add(updated);
        }
        var receipts = _state.ArenaReceipts;
        _state.ArenaRecords = records;
        _state.ArenaReceipts = KeepRecentReceipts([.. (receipts ?? []).Where(item => item is not null), receipt]);
        if (Battle.BattleReward.Retail) AddBattleHonorLocked(receipt);
        return true;
    }
}
