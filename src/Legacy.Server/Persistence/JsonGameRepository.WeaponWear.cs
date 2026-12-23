using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IWeaponWearRepository
{
    public IReadOnlyList<WeaponWearResult> WearWeapons(IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(roll);
        List<WeaponWearResult> results;
        lock (_gate)
        {
            var previous = new Dictionary<int, Character>();
            results = WearWeaponsLocked(entries, roll, previous);
            if (previous.Count == 0)
                return results;
            try
            {
                Save();
            }
            catch
            {
                foreach (var (index, character) in previous)
                    _state.Characters[index] = character;
                throw;
            }
        }
        return results;
    }

    /// <summary>
    /// Under <c>_gate</c>, without saving: wears every listed copy the character still owns in memory, one line per entry.
    /// </summary>
    private List<WeaponWearResult> WearWeaponsLocked(IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll,
        Dictionary<int, Character> previous)
    {
        var results = new List<WeaponWearResult>(entries.Count);
        foreach (var entry in entries)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == entry.AccountId && character.Id == entry.CharacterId);
            var weapon = index < 0 ? null : _state.Characters[index].Weapons.FirstOrDefault(item => item.Id == entry.WeaponInstanceId);
            if (weapon is null)
            {
                results.Add(new WeaponWearResult(entry, false, "the copy is gone"));
                continue;
            }
            var worn = WeaponWear.AfterBattle(weapon, entry.Level, entry.Players, roll, out var note, entry.Support);
            if (ReferenceEquals(worn, weapon))
            {
                results.Add(new WeaponWearResult(entry, false, note));
                continue;
            }
            var character = _state.Characters[index];
            previous.TryAdd(index, character);
            _state.Characters[index] = character with
            {
                Weapons = Array.AsReadOnly(character.Weapons.Select(item => item.Id == weapon.Id ? worn : item).ToArray()),
                SavedAt = CurrentUnixTimeSeconds(),
            };
            results.Add(new WeaponWearResult(entry, true, note));
        }
        return results;
    }
}
