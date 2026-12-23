using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// <see cref="ITestingArsenalRepository.TradeWeapons"/> in the JSON save: the copies, the arsenal record of a copy that leaves and the gold
/// in one save, all put back when the save fails.
/// </summary>
public sealed partial class JsonGameRepository
{
    public WeaponTradeResult TradeWeapons(int accountId, int characterId, DateTimeOffset characterCreatedAt, WeaponTrade trade)
    {
        WeaponTradeChecks.Validate(trade);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId &&
                item.CreatedAt == characterCreatedAt);
            if (index < 0)
                return new(WeaponTradeOutcome.UnknownCharacter, null, null, []);
            var character = _state.Characters[index];
            var economy = EconomyOf(character);
            if (WeaponTradeChecks.Refusal(character, economy, trade) is { } refusal)
                return new(refusal, SnapshotCharacter(character), economy, []);

            var previousEconomies = _state.CharacterEconomies;
            var previousRevision = _state.EconomyRevision;
            var previousCopies = _state.ArsenalCopies;
            var previousNextId = _state.NextWeaponInstanceId;
            var added = new List<WeaponInstance>();
            try
            {
                foreach (var copy in trade.Add)
                    added.Add(WeaponInstance.CreateFresh(AllocateWeaponInstanceId(_state), copy.CatalogId, copy.Rank));
                if (ArsenalCopyOf(character) is { } arsenal && trade.Remove.Contains(arsenal.WeaponInstanceId))
                    EndArsenalCopy(arsenal);
                _state.Characters[index] = NormalizeCharacterWeaponInventory(character with
                {
                    Weapons = Array.AsReadOnly(character.Weapons.Where(item => !trade.Remove.Contains(item.Id)).Concat(added).ToArray()),
                    SavedAt = CurrentUnixTimeSeconds(),
                });
                if (trade.Gold != 0)
                {
                    var record = new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, economy.Gold + trade.Gold,
                        economy.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList(), economy.LegacyPoints);
                    _state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                        (item.AccountId != accountId || item.CharacterId != characterId)).Append(record).ToList();
                    _state.EconomyRevision = CurrentEconomyRevision;
                }
                Save();
            }
            catch
            {
                _state.Characters[index] = character;
                _state.CharacterEconomies = previousEconomies;
                _state.EconomyRevision = previousRevision;
                _state.ArsenalCopies = previousCopies;
                _state.NextWeaponInstanceId = previousNextId;
                throw;
            }
            var saved = _state.Characters[index];
            return new(WeaponTradeOutcome.Done, SnapshotCharacter(saved), EconomyOf(saved), added.AsReadOnly());
        }
    }
}
