using System.Text.Json;
using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>Copies a JSON save (<see cref="JsonGameRepository"/>'s file) into an empty database, keeping every id.</summary>
public sealed partial class PostgresGameRepository
{

    private sealed record ImportedEconomy(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, long Gold,
        List<ItemStack>? Items, long? LegacyPoints);

    private sealed record ImportedAppearance(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt,
        byte BodyType, short Face, short Hairstyle, byte Personality, short SkinColor, short HairColor, short EyeColor);

    private sealed record ImportedCompletion(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt,
        DateTimeOffset CompletedAt);

    private sealed record ImportedArsenalCopy(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt,
        int WeaponInstanceId);

    private sealed class ImportedState
    {
        public int WeaponCatalogRevision { get; set; }
        public int WeaponInventoryRevision { get; set; }
        public int? EconomyRevision { get; set; }
        public int NextAccountId { get; set; } = 1;
        public int NextCharacterId { get; set; } = 1;
        public int NextWeaponInstanceId { get; set; } = 1;
        public List<Account> Accounts { get; set; } = [];
        public List<Character> Characters { get; set; } = [];
        public List<ImportedEconomy>? CharacterEconomies { get; set; }
        public List<ImportedAppearance>? SavedAppearances { get; set; }
        public List<ArenaRecord>? ArenaRecords { get; set; }
        public List<ArenaMatchReceipt>? ArenaReceipts { get; set; }
        public List<CampaignRecord>? CampaignRecords { get; set; }
        public List<ImportedCompletion>? HouseIntroductionCompletions { get; set; }
        public List<ImportedCompletion>? RulerGreetingCompletions { get; set; }
        public List<ImportedArsenalCopy>? ArsenalCopies { get; set; }
    }

    /// <summary>Imports the save at <paramref name="jsonPath"/>; returns one line per kind of row for the log.</summary>
    public IReadOnlyList<string> ImportJsonState(string jsonPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonPath);
        var state = JsonSerializer.Deserialize<ImportedState>(File.ReadAllText(jsonPath),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidDataException("The JSON save is empty.");
        if (state.WeaponCatalogRevision != 1 || state.WeaponInventoryRevision != 1 || state.EconomyRevision is not (null or 1))
            throw new InvalidDataException(
                "The JSON save is from an older revision; start the server once with it (json storage) to migrate it first.");
        return Run((connection, transaction) =>
        {
            Touched(AllCharacters);
            using (var any = new NpgsqlCommand("select 1 from accounts limit 1", connection, transaction))
                if (any.ExecuteScalar() is not null)
                    throw new InvalidOperationException("The database already holds accounts; import needs an empty one.");

            var report = new List<string>();
            foreach (var account in state.Accounts)
            {
                using var insert = new NpgsqlCommand(
                    "insert into accounts (id, username, password_algorithm, password_iterations, password_salt, " +
                    "password_hash, eula_accepted, created_at) values (@id, @u, @alg, @it, @salt, @hash, @eula, @at)",
                    connection, transaction);
                var p = insert.Parameters;
                p.AddWithValue("id", account.Id);
                p.AddWithValue("u", account.Username);
                p.AddWithValue("alg", account.Password.Algorithm);
                p.AddWithValue("it", account.Password.Iterations);
                p.AddWithValue("salt", account.Password.Salt);
                p.AddWithValue("hash", account.Password.Hash);
                p.AddWithValue("eula", account.EulaAccepted);
                p.AddWithValue("at", Microseconds(account.CreatedAt));
                insert.ExecuteNonQuery();
            }
            report.Add($"{state.Accounts.Count} accounts");

            var live = new Dictionary<(int, int), DateTimeOffset>();
            var weapons = 0;
            var weaponIds = new HashSet<int>();
            foreach (var character in state.Characters)
            {
                if (character.EquippedWeaponInstanceId != 0 &&
                    character.Weapons.All(weapon => weapon.Id != character.EquippedWeaponInstanceId))
                    throw new InvalidDataException(
                        $"Character {character.Id} does not own equipped weapon instance {character.EquippedWeaponInstanceId}.");
                using (var insert = new NpgsqlCommand(
                    "insert into characters (id, account_id, name, name_key, origin, gender, body_type, face, hairstyle, personality, " +
                    "skin_color, hair_color, eye_color, head_equipment_id, torso_equipment_id, arms_equipment_id, " +
                    "legs_equipment_id, cape_equipment_id, server_id, saved_at, created_at, first_battle_completed, force, " +
                    "equipped_weapon_instance_id, house_furniture_owned) values (@id, @a, @n, @k, @o, @g, @b, @f, @h, @p, @sk, " +
                    "@hc, @ec, @he, @to, @ar, @le, @ca, @srv, @s, @at, @fb, @force, @eq, @owned)", connection, transaction))
                {
                    var p = insert.Parameters;
                    p.AddWithValue("id", character.Id);
                    p.AddWithValue("a", character.AccountId);
                    p.AddWithValue("n", character.Name);
                    p.AddWithValue("k", NameKeys.Of(character.Name));
                    p.AddWithValue("o", character.Origin);
                    p.AddWithValue("g", (short)character.Gender);
                    p.AddWithValue("b", (short)character.BodyType);
                    p.AddWithValue("f", character.Face);
                    p.AddWithValue("h", character.Hairstyle);
                    p.AddWithValue("p", (short)character.Personality);
                    p.AddWithValue("sk", character.SkinColor);
                    p.AddWithValue("hc", character.HairColor);
                    p.AddWithValue("ec", character.EyeColor);
                    p.AddWithValue("he", (int)character.HeadEquipmentId);
                    p.AddWithValue("to", (int)character.TorsoEquipmentId);
                    p.AddWithValue("ar", (int)character.ArmsEquipmentId);
                    p.AddWithValue("le", (int)character.LegsEquipmentId);
                    p.AddWithValue("ca", (int)character.CapeEquipmentId);
                    p.AddWithValue("srv", (short)character.ServerId);
                    p.AddWithValue("s", (long)character.SavedAt);
                    p.AddWithValue("at", Microseconds(character.CreatedAt));
                    p.AddWithValue("fb", character.FirstBattleCompleted);
                    p.AddWithValue("force", (short)character.Force);
                    p.AddWithValue("eq", character.EquippedWeaponInstanceId);
                    p.AddWithValue("owned", character.HouseFurniture is not null);
                    insert.ExecuteNonQuery();
                }
                foreach (var weapon in character.Weapons)
                {
                    if (weapon is null)
                        throw new InvalidDataException($"Character {character.Id} has a null weapon instance.");
                    if (!weaponIds.Add(weapon.Id))
                        throw new InvalidDataException($"Weapon-instance ID {weapon.Id} is owned more than once.");
                    WriteWeapon(connection, transaction, character.Id, weapon);
                    weapons++;
                }
                foreach (var item in SnapshotHouseFurniture(character.HouseFurniture ?? []))
                    WriteFurniture(connection, transaction, character.Id, item);
                using (var progress = new NpgsqlCommand(
                    "insert into character_progress (character_id) values (@c)", connection, transaction))
                {
                    progress.Parameters.AddWithValue("c", character.Id);
                    progress.ExecuteNonQuery();
                }
                live[(character.AccountId, character.Id)] = character.CreatedAt;
            }
            report.Add($"{state.Characters.Count} characters, {weapons} weapons");

            bool Live(int accountId, int characterId, DateTimeOffset createdAt) =>
                live.TryGetValue((accountId, characterId), out var stored) && stored == createdAt;
            var skipped = 0;

            foreach (var economy in state.CharacterEconomies ?? [])
            {
                if (economy is null || !Live(economy.AccountId, economy.CharacterId, economy.CharacterCreatedAt))
                {
                    skipped++;
                    continue;
                }
                WriteEconomy(connection, transaction, economy.CharacterId, economy.Gold,
                    economy.LegacyPoints ?? CharacterEconomy.StartingLegacyPoints,
                    (economy.Items ?? []).Where(item => item is not null && item.Quantity > 0)
                        .GroupBy(item => item.ItemId).ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity)));
            }
            foreach (var saved in state.SavedAppearances ?? [])
            {
                if (saved is null || !Live(saved.AccountId, saved.CharacterId, saved.CharacterCreatedAt))
                {
                    skipped++;
                    continue;
                }
                using var insert = new NpgsqlCommand(
                    "insert into saved_appearances (character_id, body_type, face, hairstyle, personality, skin_color, " +
                    "hair_color, eye_color) values (@c, @b, @f, @h, @p, @sk, @hc, @ec)", connection, transaction);
                var p = insert.Parameters;
                p.AddWithValue("c", saved.CharacterId);
                p.AddWithValue("b", (short)saved.BodyType);
                p.AddWithValue("f", saved.Face);
                p.AddWithValue("h", saved.Hairstyle);
                p.AddWithValue("p", (short)saved.Personality);
                p.AddWithValue("sk", saved.SkinColor);
                p.AddWithValue("hc", saved.HairColor);
                p.AddWithValue("ec", saved.EyeColor);
                insert.ExecuteNonQuery();
            }
            foreach (var (list, table) in new[]
                     {
                         (state.HouseIntroductionCompletions, "house_introductions"),
                         (state.RulerGreetingCompletions, "ruler_greetings"),
                     })
                foreach (var completion in list ?? [])
                {
                    if (completion is null || !Live(completion.AccountId, completion.CharacterId, completion.CharacterCreatedAt))
                    {
                        skipped++;
                        continue;
                    }
                    using var insert = new NpgsqlCommand(
                        $"insert into {table} (character_id, completed_at) values (@c, @at)", connection, transaction);
                    insert.Parameters.AddWithValue("c", completion.CharacterId);
                    insert.Parameters.AddWithValue("at", Microseconds(completion.CompletedAt));
                    insert.ExecuteNonQuery();
                }
            foreach (var copy in state.ArsenalCopies ?? [])
            {
                if (copy is null || !Live(copy.AccountId, copy.CharacterId, copy.CharacterCreatedAt))
                {
                    skipped++;
                    continue;
                }
                using var insert = new NpgsqlCommand(
                    "insert into arsenal_copies (character_id, weapon_instance_id) values (@c, @w)", connection, transaction);
                insert.Parameters.AddWithValue("c", copy.CharacterId);
                insert.Parameters.AddWithValue("w", copy.WeaponInstanceId);
                insert.ExecuteNonQuery();
            }
            foreach (var record in state.ArenaRecords ?? [])
            {
                if (record is null || !Live(record.AccountId, record.CharacterId, record.CharacterCreatedAt))
                {
                    skipped++;
                    continue;
                }
                using var insert = new NpgsqlCommand(
                    $"insert into arena_records (character_id, mode, {ArenaRecordColumns}) values (@c, @mode, @m, @v, @d, " +
                    "@dr, @k, @w, @h, @s, @tk, @o, @u)", connection, transaction);
                var p = insert.Parameters;
                p.AddWithValue("c", record.CharacterId);
                p.AddWithValue("mode", (short)record.Mode);
                p.AddWithValue("m", record.Matches);
                p.AddWithValue("v", record.Victories);
                p.AddWithValue("d", record.Defeats);
                p.AddWithValue("dr", record.Draws);
                p.AddWithValue("k", record.Knockouts);
                p.AddWithValue("w", record.Withdrawals);
                p.AddWithValue("h", record.Honor);
                p.AddWithValue("s", record.PlaySeconds);
                p.AddWithValue("tk", record.TotalKnockouts);
                p.AddWithValue("o", record.Occupied);
                p.AddWithValue("u", record.Upgrades);
                insert.ExecuteNonQuery();
            }
            foreach (var record in state.CampaignRecords ?? [])
            {
                if (record is null || !Live(record.AccountId, record.CharacterId, record.CharacterCreatedAt))
                {
                    skipped++;
                    continue;
                }
                using var insert = new NpgsqlCommand(
                    "insert into campaign_records (character_id, sorties, victories, defeats, knockouts, bases_captured, " +
                    "officers_defeated, flask_upgrades, honor, play_seconds, last_battle_key) values (@c, @so, @v, @d, @k, " +
                    "@b, @o, @f, @h, @s, @key)", connection, transaction);
                var p = insert.Parameters;
                p.AddWithValue("c", record.CharacterId);
                p.AddWithValue("so", record.Sorties);
                p.AddWithValue("v", record.Victories);
                p.AddWithValue("d", record.Defeats);
                p.AddWithValue("k", record.Knockouts);
                p.AddWithValue("b", record.BasesCaptured);
                p.AddWithValue("o", record.OfficersDefeated);
                p.AddWithValue("f", record.FlaskUpgrades);
                p.AddWithValue("h", record.Honor);
                p.AddWithValue("s", record.PlaySeconds);
                p.AddWithValue("key", record.LastBattleKey);
                insert.ExecuteNonQuery();
            }
            var receipts = 0;
            foreach (var receipt in state.ArenaReceipts ?? [])
            {
                if (receipt is null)
                    continue;
                using (var insert = new NpgsqlCommand(
                    "insert into arena_receipts (match_id, mode, finished_at, elapsed_seconds, code, first_team_knockouts, " +
                    "second_team_knockouts) values (@m, @mode, @at, @e, @code, @k1, @k2)", connection, transaction))
                {
                    var p = insert.Parameters;
                    p.AddWithValue("m", receipt.MatchId);
                    p.AddWithValue("mode", (short)receipt.Mode);
                    p.AddWithValue("at", Microseconds(receipt.FinishedAt));
                    p.AddWithValue("e", receipt.ElapsedSeconds);
                    p.AddWithValue("code", (short)receipt.Code);
                    p.AddWithValue("k1", receipt.FirstTeamKnockouts);
                    p.AddWithValue("k2", receipt.SecondTeamKnockouts);
                    insert.ExecuteNonQuery();
                }
                for (var position = 0; position < receipt.Participants.Count; position++)
                    WriteParticipant(connection, transaction, receipt.MatchId, position, receipt.Participants[position]);
                receipts++;
            }
            report.Add($"{receipts} Arena receipts; {skipped} rows of deleted characters skipped");

            var nextWeapon = Math.Max(state.NextWeaponInstanceId,
                state.Characters.SelectMany(character => character.Weapons).Select(weapon => weapon.Id + 1).DefaultIfEmpty(1).Max());
            // Ids are never handed out twice: the counters continue after the JSON store's own counters.
            var nextAccount = Math.Max(state.NextAccountId, state.Accounts.Select(account => account.Id + 1).DefaultIfEmpty(1).Max());
            var nextCharacter = Math.Max(state.NextCharacterId,
                state.Characters.Select(character => character.Id + 1).DefaultIfEmpty(1).Max());
            using (var sequences = new NpgsqlCommand(
                "select setval(pg_get_serial_sequence('accounts', 'id'), @account, false); " +
                "select setval(pg_get_serial_sequence('characters', 'id'), @character, false); " +
                "select setval('weapon_instance_id_seq', @weapon, false)", connection, transaction))
            {
                sequences.Parameters.AddWithValue("account", (long)nextAccount);
                sequences.Parameters.AddWithValue("character", (long)nextCharacter);
                sequences.Parameters.AddWithValue("weapon", (long)nextWeapon);
                sequences.ExecuteNonQuery();
            }
            report.Add($"next ids: account {nextAccount}, character {nextCharacter}, weapon copy {nextWeapon}");
            return (IReadOnlyList<string>)report;
        });
    }
}
