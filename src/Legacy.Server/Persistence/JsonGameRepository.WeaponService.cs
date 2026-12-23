using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IWeaponServiceRepository
{
    public WeaponServiceResult ApplyWeaponService(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        WeaponInstance expected, WeaponInstance updated, WeaponServiceCharge charge)
    {
        WeaponServiceChecks.Validate(expected, updated, charge);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId &&
                item.CreatedAt == characterCreatedAt);
            if (index < 0)
                return new(WeaponServiceOutcome.UnknownCharacter, null, null);
            var character = _state.Characters[index];
            var economy = EconomyOf(character);
            var weapon = character.Weapons.FirstOrDefault(item => item.Id == expected.Id);
            if (weapon is null)
                return new(WeaponServiceOutcome.WeaponGone, null, economy);
            if (weapon != expected)
                return new(WeaponServiceOutcome.WeaponChanged, weapon, economy);
            if (charge.Gold > economy.Gold)
                return new(WeaponServiceOutcome.InsufficientGold, weapon, economy);
            if (charge.LegacyPoints > economy.LegacyPoints)
                return new(WeaponServiceOutcome.InsufficientLegacyPoints, weapon, economy);
            if (charge.Items.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new(WeaponServiceOutcome.NotEnoughItems, weapon, economy);
            var arsenalCopy = ServicedArsenalCopy(character, expected.Id);
            if (Game.ArmorySlots.Active) { if (arsenalCopy is not null && character.Weapons.Count >= Game.ArmorySlots.Capacity) return new(WeaponServiceOutcome.ArmoryFull, weapon, economy); } else
            if (arsenalCopy is not null && !ArsenalTemperPolicy.HasRoom(character.Weapons.Count))
                return new(WeaponServiceOutcome.ArmoryFull, weapon, economy);

            var items = economy.Items
                .Select(item => new ItemStackRecord(item.ItemId,
                    item.Quantity - (charge.Items.FirstOrDefault(taken => taken.ItemId == item.ItemId)?.Quantity ?? 0)))
                .Where(item => item.Quantity > 0)
                .ToList();
            var record = new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, economy.Gold - charge.Gold, items,
                economy.LegacyPoints - charge.LegacyPoints);
            var previousEconomies = _state.CharacterEconomies;
            var previousRevision = _state.EconomyRevision;
            var previousArsenalCopies = _state.ArsenalCopies;
            try
            {
                EndArsenalCopy(arsenalCopy);
                _state.Characters[index] = NormalizeCharacterWeaponInventory(character with
                {
                    Weapons = Array.AsReadOnly(character.Weapons.Select(item => item.Id == updated.Id ? updated : item).ToArray()),
                    SavedAt = CurrentUnixTimeSeconds(),
                });
                _state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).Append(record).ToList();
                _state.EconomyRevision = CurrentEconomyRevision;
                Save();
            }
            catch
            {
                _state.Characters[index] = character;
                _state.CharacterEconomies = previousEconomies;
                _state.EconomyRevision = previousRevision;
                _state.ArsenalCopies = previousArsenalCopies;
                throw;
            }
            if (TestWalletPolicy.Full) return new(WeaponServiceOutcome.Applied, updated, TestWalletPolicy.Read(Snapshot(record)), arsenalCopy is not null); else
            return new(WeaponServiceOutcome.Applied, updated, Snapshot(record), arsenalCopy is not null);
        }
    }
}
