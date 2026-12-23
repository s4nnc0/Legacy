using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : ITestingArsenalRepository
{
    private sealed record ArsenalCopyRecord(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, int WeaponInstanceId);

    private sealed partial class State
    {
        public List<ArsenalCopyRecord>? ArsenalCopies { get; set; }
    }

    public Character? EquipArsenalWeapon(int accountId, int characterId, ushort catalogId, byte catalogRank)
    {
        if (catalogId == 0)
            return null;
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId);
            if (index < 0)
                return null;
            var original = _state.Characters[index];
            var record = ArsenalCopyOf(original);
            var copy = record is null ? null : original.Weapons.FirstOrDefault(item => item.Id == record.WeaponInstanceId);
            var own = original.Weapons.Where(item => item.Id != copy?.Id).ToArray();
            var previousCopies = _state.ArsenalCopies;
            var previousNextId = _state.NextWeaponInstanceId;
            try
            {
                WeaponInstance target;
                WeaponInstance? kept;
                if (own.Where(item => item.CatalogId == catalogId).OrderBy(item => item.Id).FirstOrDefault() is { } owned)
                    (target, kept) = (owned, null);
                else if (copy is not null && copy.CatalogId == catalogId)
                    (target, kept) = (copy, copy);
                else
                {
                    target = WeaponInstance.CreateFresh(AllocateWeaponInstanceId(_state), catalogId, catalogRank);
                    kept = target;
                }
                var weapons = kept is null ? own : [.. own, kept];
                var unchanged = original.EquippedWeaponInstanceId == target.Id && ReferenceEquals(kept, copy) &&
                    (copy is not null || record is null);
                if (unchanged)
                    return SnapshotCharacter(original);
                _state.Characters[index] = NormalizeCharacterWeaponInventory(original with
                {
                    Weapons = Array.AsReadOnly(weapons),
                    EquippedWeaponInstanceId = target.Id,
                    SavedAt = CurrentUnixTimeSeconds()
                });
                _state.ArsenalCopies = (previousCopies ?? []).Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).ToList();
                if (kept is not null)
                    _state.ArsenalCopies.Add(new ArsenalCopyRecord(accountId, characterId, original.CreatedAt, kept.Id));
                Save();
            }
            catch
            {
                _state.Characters[index] = original;
                _state.ArsenalCopies = previousCopies;
                _state.NextWeaponInstanceId = previousNextId;
                throw;
            }
            return SnapshotCharacter(_state.Characters[index]);
        }
    }

    public IReadOnlyList<string> ReleaseArsenalCopies(Func<Character, ushort, bool> keeps)
    {
        ArgumentNullException.ThrowIfNull(keeps);
        lock (_gate)
        {
            if (_state.ArsenalCopies is not { Count: > 0 } records)
                return [];
            var previousCharacters = _state.Characters.ToList();
            var previousCopies = records;
            var changed = new List<string>();
            var remaining = new List<ArsenalCopyRecord>();
            try
            {
                foreach (var record in records)
                {
                    if (record is null)
                        continue;
                    var index = _state.Characters.FindIndex(item => item.AccountId == record.AccountId &&
                        item.Id == record.CharacterId && item.CreatedAt == record.CharacterCreatedAt);
                    var copy = index < 0 ? null : _state.Characters[index].Weapons.FirstOrDefault(item => item.Id == record.WeaponInstanceId);
                    if (copy is null)
                    {
                        changed.Add($"a record of character {record.CharacterId} without its copy {record.WeaponInstanceId}");
                        continue;
                    }
                    var character = _state.Characters[index];
                    if (keeps(character, copy.CatalogId))
                    {
                        remaining.Add(record);
                        continue;
                    }
                    var own = character.Weapons.Where(item => item.Id != copy.Id).OrderBy(item => item.Id).ToArray();
                    if (own.Length == 0)
                    {
                        // The arsenal copy is the character's only weapon: it stays an arsenal copy (and is logged) rather than becoming a
                        // weapon of its own.
                        remaining.Add(record);
                        changed.Add($"{character.Name} keeps weapon {copy.CatalogId} (copy {copy.Id}): it has no weapon of its own");
                        continue;
                    }
                    var equipped = character.EquippedWeaponInstanceId == copy.Id ? own[0].Id : character.EquippedWeaponInstanceId;
                    _state.Characters[index] = NormalizeCharacterWeaponInventory(character with
                    {
                        Weapons = Array.AsReadOnly(own),
                        EquippedWeaponInstanceId = equipped,
                        SavedAt = CurrentUnixTimeSeconds()
                    });
                    changed.Add($"{character.Name} gave back weapon {copy.CatalogId} (copy {copy.Id})");
                }
                if (changed.Count == 0)
                    return [];
                _state.ArsenalCopies = remaining;
                Save();
            }
            catch
            {
                for (var index = 0; index < previousCharacters.Count; index++)
                    _state.Characters[index] = previousCharacters[index];
                _state.ArsenalCopies = previousCopies;
                throw;
            }
            return changed;
        }
    }

    private ArsenalCopyRecord? ArsenalCopyOf(Character character) =>
        _state.ArsenalCopies?.FirstOrDefault(item => item is not null && item.AccountId == character.AccountId &&
            item.CharacterId == character.Id && item.CharacterCreatedAt == character.CreatedAt);
}
