using Legacy.Server.Domain;
using Legacy.Server.Game;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>
/// Introductions (House, the ruler's greeting with the starter weapon), the testing arsenal's single copy per character, and the wear a
/// finished battle puts on weapon copies.
/// </summary>
public sealed partial class PostgresGameRepository : IHouseIntroductionRepository, IOutdoorIntroductionRepository,
    ITestingArsenalRepository, IWeaponWearRepository
{
    public bool IsHouseIntroductionCompleted(int accountId, int characterId) =>
        Run((connection, transaction) => HouseIntroductionDone(connection, transaction, accountId, characterId));

    public bool TryCompleteHouseIntroduction(int accountId, int characterId, DateTimeOffset characterCreatedAt) =>
        Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return false;
            if (HouseIntroductionDone(connection, transaction, accountId, characterId))
                return true;
            MarkDone(connection, transaction, "house_introductions", characterId);
            return true;
        });

    public bool IsRulerGreetingCompleted(int accountId, int characterId) =>
        Run((connection, transaction) => RulerGreetingDone(connection, transaction, accountId, characterId));

    public bool TryCompleteRulerGreetingAndGrantWeapon(int accountId, int characterId, DateTimeOffset characterCreatedAt) =>
        Run((connection, transaction) =>
        {
            var original = ReadCharacter(connection, transaction, accountId, characterId, forUpdate: true);
            if (original is null || original.CreatedAt != characterCreatedAt)
                return false;
            if (original.FirstBattleCompleted || !HouseIntroductionDone(connection, transaction, accountId, characterId))
                return false;
            if (RulerGreetingDone(connection, transaction, accountId, characterId))
                return true;
            var weapon = original.Weapons.FirstOrDefault(item =>
                item.CatalogId == CharacterDefaults.FirstBattleStarterWeaponCatalogId);
            if (weapon is null)
            {
                weapon = WeaponInstance.CreateFresh(AllocateWeaponInstanceId(connection, transaction),
                    CharacterDefaults.FirstBattleStarterWeaponCatalogId, CharacterDefaults.FirstBattleStarterWeaponCatalogRank);
                WriteWeapon(connection, transaction, characterId, weapon);
                SetEquippedWeapon(connection, transaction, characterId,
                    original.EquippedWeaponInstanceId == 0 ? weapon.Id : original.EquippedWeaponInstanceId);
            }
            else if (original.EquippedWeaponInstanceId == 0)
                SetEquippedWeapon(connection, transaction, characterId, weapon.Id);
            MarkDone(connection, transaction, "ruler_greetings", characterId);
            return true;
        });

    public Character? EquipArsenalWeapon(int accountId, int characterId, ushort catalogId, byte catalogRank)
    {
        if (catalogId == 0)
            return null;
        return Run((connection, transaction) =>
        {
            var original = ReadCharacter(connection, transaction, accountId, characterId, forUpdate: true);
            if (original is null)
                return null;
            var recordId = ArsenalCopyId(connection, transaction, characterId);
            var copy = recordId is null ? null : original.Weapons.FirstOrDefault(item => item.Id == recordId);
            var own = original.Weapons.Where(item => item.Id != copy?.Id).ToArray();
            WeaponInstance target;
            WeaponInstance? kept;
            if (own.Where(item => item.CatalogId == catalogId).OrderBy(item => item.Id).FirstOrDefault() is { } owned)
                (target, kept) = (owned, null);
            else if (copy is not null && copy.CatalogId == catalogId)
                (target, kept) = (copy, copy);
            else
            {
                target = WeaponInstance.CreateFresh(AllocateWeaponInstanceId(connection, transaction), catalogId, catalogRank);
                kept = target;
            }
            var unchanged = original.EquippedWeaponInstanceId == target.Id && ReferenceEquals(kept, copy) &&
                (copy is not null || recordId is null);
            if (unchanged)
                return original;
            if (copy is not null && !ReferenceEquals(kept, copy))
                DeleteWeapon(connection, transaction, characterId, copy.Id);
            if (kept is not null && !ReferenceEquals(kept, copy))
                WriteWeapon(connection, transaction, characterId, kept);
            SetEquippedWeapon(connection, transaction, characterId, target.Id);
            using (var clear = new NpgsqlCommand("delete from arsenal_copies where character_id = @c", connection, transaction))
            {
                clear.Parameters.AddWithValue("c", characterId);
                clear.ExecuteNonQuery();
            }
            if (kept is not null)
            {
                using var record = new NpgsqlCommand(
                    "insert into arsenal_copies (character_id, weapon_instance_id) values (@c, @w)", connection, transaction);
                record.Parameters.AddWithValue("c", characterId);
                record.Parameters.AddWithValue("w", kept.Id);
                record.ExecuteNonQuery();
            }
            return ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
        });
    }

    public IReadOnlyList<string> ReleaseArsenalCopies(Func<Character, ushort, bool> keeps)
    {
        ArgumentNullException.ThrowIfNull(keeps);
        return Run((connection, transaction) =>
        {
            var records = new List<(int CharacterId, int AccountId, int WeaponId)>();
            using (var command = new NpgsqlCommand(
                "select a.character_id, c.account_id, a.weapon_instance_id from arsenal_copies a join characters c on " +
                "c.id = a.character_id order by a.character_id for update of a, c", connection, transaction))
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    records.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
            var changed = new List<string>();
            foreach (var (characterId, accountId, weaponId) in records)
            {
                var character = ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false)!;
                var copy = character.Weapons.FirstOrDefault(item => item.Id == weaponId);
                if (copy is null)
                {
                    changed.Add($"a record of character {characterId} without its copy {weaponId}");
                    DropArsenalRecord(connection, transaction, characterId);
                    continue;
                }
                if (keeps(character, copy.CatalogId))
                    continue;
                var own = character.Weapons.Where(item => item.Id != copy.Id).OrderBy(item => item.Id).ToArray();
                if (own.Length == 0)
                {
                    // The arsenal copy is the character's only weapon: it stays an arsenal copy (and is logged) rather than becoming a
                    // weapon of its own.
                    changed.Add($"{character.Name} keeps weapon {copy.CatalogId} (copy {copy.Id}): it has no weapon of its own");
                    continue;
                }
                if (character.EquippedWeaponInstanceId == copy.Id)
                    SetEquippedWeapon(connection, transaction, characterId, own[0].Id);
                else
                    TouchCharacter(connection, transaction, characterId);
                DeleteWeapon(connection, transaction, characterId, copy.Id);
                DropArsenalRecord(connection, transaction, characterId);
                changed.Add($"{character.Name} gave back weapon {copy.CatalogId} (copy {copy.Id})");
            }
            return (IReadOnlyList<string>)changed;
        });
    }

    public IReadOnlyList<WeaponWearResult> WearWeapons(IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(roll);
        return Run((connection, transaction) =>
        {
            LockCharactersInOrder(connection, transaction, entries.Select(item => item.CharacterId));
            return (IReadOnlyList<WeaponWearResult>)WearWeaponsIn(connection, transaction, entries, roll);
        });
    }

    private static List<WeaponWearResult> WearWeaponsIn(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll, ResultDeadline? due = null)
    {
        var results = new List<WeaponWearResult>(entries.Count);
        foreach (var entry in entries)
        {
            due?.Check();
            var character = ReadCharacter(connection, transaction, entry.AccountId, entry.CharacterId, forUpdate: true);
            var weapon = character?.Weapons.FirstOrDefault(item => item.Id == entry.WeaponInstanceId);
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
            due?.Check();
            WriteWeapon(connection, transaction, entry.CharacterId, worn);
            TouchCharacter(connection, transaction, entry.CharacterId);
            results.Add(new WeaponWearResult(entry, true, note));
        }
        return results;
    }

    private static bool HouseIntroductionDone(NpgsqlConnection connection, NpgsqlTransaction transaction, int accountId,
        int characterId)
    {
        using var command = new NpgsqlCommand(
            "select c.first_battle_completed or exists (select 1 from house_introductions h where h.character_id = c.id) " +
            "from characters c where c.account_id = @a and c.id = @c", connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is true;
    }

    private static bool RulerGreetingDone(NpgsqlConnection connection, NpgsqlTransaction transaction, int accountId,
        int characterId)
    {
        using var command = new NpgsqlCommand(
            "select 1 from ruler_greetings g join characters c on c.id = g.character_id where c.account_id = @a and " +
            "c.id = @c", connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is not null;
    }

    private static void MarkDone(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, int characterId)
    {
        // The table name is one of this file's constants, never input.
        using var command = new NpgsqlCommand(
            $"insert into {table} (character_id, completed_at) values (@c, @at) on conflict (character_id) do nothing",
            connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("at", Microseconds(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
    }

    private static int? ArsenalCopyId(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        using var command = new NpgsqlCommand(
            "select weapon_instance_id from arsenal_copies where character_id = @c", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is int id ? id : null;
    }

    private static void DropArsenalRecord(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        using var command = new NpgsqlCommand("delete from arsenal_copies where character_id = @c", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.ExecuteNonQuery();
    }
}
