using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IOutdoorIntroductionRepository
{
    private sealed record RulerGreetingCompletion(
        int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, DateTimeOffset CompletedAt);

    private sealed partial class State
    {
        public List<RulerGreetingCompletion>? RulerGreetingCompletions { get; set; }
    }

    public bool IsRulerGreetingCompleted(int accountId, int characterId)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            return character is not null && _state.RulerGreetingCompletions?.Any(item => item is not null &&
                item.AccountId == accountId && item.CharacterId == characterId &&
                item.CharacterCreatedAt == character.CreatedAt) == true;
        }
    }

    public bool TryCompleteRulerGreetingAndGrantWeapon(int accountId, int characterId, DateTimeOffset characterCreatedAt)
    {
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId &&
                item.Id == characterId && item.CreatedAt == characterCreatedAt);
            if (index < 0) return false;
            var original = _state.Characters[index];
            if (original.FirstBattleCompleted || !IsHouseIntroductionCompleted(accountId, characterId)) return false;
            if (IsRulerGreetingCompleted(accountId, characterId)) return true;

            var previousProgress = _state.RulerGreetingCompletions;
            var previousNextId = _state.NextWeaponInstanceId;
            try
            {
                var weapon = original.Weapons.FirstOrDefault(item => item.CatalogId == CharacterDefaults.FirstBattleStarterWeaponCatalogId);
                var weapons = original.Weapons;
                if (weapon is null)
                {
                    // testing.progression retail: the Instructor's Bronze Spear as the client draws it (Game.Scenario.RetailStarterSpear).
                    if (Legacy.Server.Configuration.ProgressionRules.Retail) weapon = Legacy.Server.Game.Scenario.RetailStarterSpear.Create(AllocateWeaponInstanceId(_state)); else
                    weapon = WeaponInstance.CreateFresh(AllocateWeaponInstanceId(_state),
                        CharacterDefaults.FirstBattleStarterWeaponCatalogId, CharacterDefaults.FirstBattleStarterWeaponCatalogRank);
                    weapons = Array.AsReadOnly(original.Weapons.Append(weapon).OrderBy(item => item.Id).ToArray());
                }
                if (!ReferenceEquals(weapons, original.Weapons) || original.EquippedWeaponInstanceId == 0)
                    _state.Characters[index] = NormalizeCharacterWeaponInventory(original with
                    {
                        Weapons = weapons,
                        EquippedWeaponInstanceId = original.EquippedWeaponInstanceId == 0 ? weapon.Id : original.EquippedWeaponInstanceId,
                        SavedAt = CurrentUnixTimeSeconds()
                    });
                _state.RulerGreetingCompletions = (previousProgress ?? []).Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).ToList();
                _state.RulerGreetingCompletions.Add(new(accountId, characterId, characterCreatedAt, DateTimeOffset.UtcNow));
                Save();
            }
            catch
            {
                _state.Characters[index] = original;
                _state.RulerGreetingCompletions = previousProgress;
                _state.NextWeaponInstanceId = previousNextId;
                throw;
            }
            return true;
        }
    }
}
