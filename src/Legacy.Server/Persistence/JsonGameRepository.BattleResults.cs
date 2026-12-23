using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IBattleResultRepository
{
    public BattleResultOutcome ApplyBattleResult(BattleResult result, Func<int, int> roll)
    {
        if (_keyed)
        {
            var keyed = ApplyKeyed(result, roll);
            // testing.spirits campaign: the line of a Spirit given with a Campaign record, after the save.
            CampaignSpiritStore.Log("JSON", result.Campaign?.CharacterId ?? 0, result.Campaign?.BattleKey ?? 0, keyed.Spirit);
            return keyed;
        }
        var receipt = BattleResults.ArenaReceiptOf(result, roll);
        lock (_gate)
        {
            var previousRecords = _state.ArenaRecords;
            var previousReceipts = _state.ArenaReceipts;
            var previousProgress = _state.CharacterProgress;
            var previousCharacters = new Dictionary<int, Character>();
            try
            {
                if (!RecordArenaMatchLocked(receipt))
                    return new BattleResultOutcome(false, []);
                var wear = WearWeaponsLocked(result.Wear, roll, previousCharacters);
                Save();
                return new BattleResultOutcome(true, wear.AsReadOnly());
            }
            catch
            {
                _state.ArenaRecords = previousRecords;
                _state.ArenaReceipts = previousReceipts;
                _state.CharacterProgress = previousProgress;
                foreach (var (index, character) in previousCharacters)
                    _state.Characters[index] = character;
                throw;
            }
        }
    }
}
