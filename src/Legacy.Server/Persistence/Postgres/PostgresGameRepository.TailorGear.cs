using Legacy.Server.Domain;
using Legacy.Server.Game;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The owned gear of the Tailor's Gear panel on the PostgreSQL storage (<see cref="TailorGearStore"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The advisory lock the side table is made under ("OWNGEAR!").</summary>
    private const long OwnedGearTableLockKey = 0x4F574E4745415221;

    private const string OwnedGearTable = """
        create table if not exists owned_gear (
            character_id integer not null references characters (id) on delete cascade,
            catalog_id integer not null check (catalog_id between 1 and 49999),
            added bigint generated always as identity,
            primary key (character_id, catalog_id)
        );
        """;

    private volatile bool _ownedGearTable;

    /// <summary>
    /// The worn pieces first, then the owned rows in the order they were added; one id once (<see cref="TailorGearStore.Collect"/>).
    /// </summary>
    internal ushort[][] ReadTailorGear(CharacterProgressIdentity identity, ClientGearCatalog catalog) => Read((connection, transaction) =>
    {
        var character = ReadCharacter(connection, transaction, identity.AccountId, identity.CharacterId, forUpdate: false);
        if (character is null || character.CreatedAt != identity.CharacterCreatedAt)
            throw new InvalidDataException("Tailor gear: character identity changed.");
        return TailorGearStore.Collect(character, ReadOwnedGear(connection, transaction, identity.CharacterId), catalog);
    });

    /// <summary>
    /// One purchase, all or nothing: the piece is checked as the JSON storage checks it, then the worn pieces and the piece become owned
    /// rows and the price leaves the gold.
    /// </summary>
    internal TailorGearStore.Result BuyTailorGear(CharacterProgressIdentity identity, ushort id, ClientGearCatalog catalog)
    {
        EnsureOwnedGearTable();
        return Run((connection, transaction) =>
        {
            var character = ReadCharacter(connection, transaction, identity.AccountId, identity.CharacterId, forUpdate: true);
            if (character is null || character.CreatedAt != identity.CharacterCreatedAt)
                return new TailorGearStore.Result(TailorGearStore.Outcome.UnknownCharacter, null);
            var economy = ReadEconomy(connection, transaction, identity.CharacterId);
            var part = id / 10_000;
            if (id == 0 || part >= ClientGearCatalog.GroupCount ||
                !catalog.IsWearable(id, (ClientGearCategory)part, character.Gender) ||
                !GearCloset.StatusAllowed(id))
                return new TailorGearStore.Result(TailorGearStore.Outcome.InvalidGear, economy);

            var groups = TailorGearStore.Collect(character, ReadOwnedGear(connection, transaction, identity.CharacterId), catalog);
            if (groups[part].Contains(id))
                return new TailorGearStore.Result(TailorGearStore.Outcome.AlreadyOwned, economy);
            if (groups[part].Length >= GearSlots.Capacity)
                return new TailorGearStore.Result(TailorGearStore.Outcome.Full, economy);
            if (economy.Gold < TailorGearPreview.Price)
                return new TailorGearStore.Result(TailorGearStore.Outcome.InsufficientGold, economy);

            // The worn pieces become rows too, so a piece the Wardrobe later takes off stays owned; then the piece bought.
            for (var group = 0; group < groups.Length; group++)
                foreach (var piece in groups[group])
                    AddOwnedGear(connection, transaction, identity.CharacterId, piece);
            AddOwnedGear(connection, transaction, identity.CharacterId, id);
            WriteEconomy(connection, transaction, identity.CharacterId, economy.Gold - TailorGearPreview.Price, economy.LegacyPoints,
                economy.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
            TouchCharacter(connection, transaction, identity.CharacterId);
            return new TailorGearStore.Result(TailorGearStore.Outcome.Bought, ReadEconomy(connection, transaction, identity.CharacterId));
        });
    }

    /// <summary>
    /// The Wardrobe's action (task 144's C2S 0A03) with owned gear: every id is a worn or owned piece of its part, or 0; each worn piece
    /// the action takes off or replaces stays owned.
    /// </summary>
    internal Character? WearTailorGear(CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds, ClientGearCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(equipmentIds);
        if (equipmentIds.Count != ClientGearCatalog.GroupCount)
            throw new ArgumentException("Five equipment IDs are required.", nameof(equipmentIds));
        EnsureOwnedGearTable();
        return Run((connection, transaction) =>
        {
            var character = ReadCharacter(connection, transaction, identity.AccountId, identity.CharacterId, forUpdate: true);
            if (character is null || character.CreatedAt != identity.CharacterCreatedAt)
                return null;
            var groups = TailorGearStore.Collect(character, ReadOwnedGear(connection, transaction, identity.CharacterId), catalog);
            for (var part = 0; part < equipmentIds.Count; part++)
                if (equipmentIds[part] != 0 && !groups[part].Contains(equipmentIds[part]))
                    return null;

            var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
            for (var part = 0; part < worn.Length; part++)
                if (worn[part] != 0 && worn[part] / 10_000 == part && worn[part] != equipmentIds[part])
                    AddOwnedGear(connection, transaction, identity.CharacterId, worn[part]);

            Touched(identity.CharacterId);
            using (var command = new NpgsqlCommand(
                "update characters set head_equipment_id = @h, torso_equipment_id = @t, arms_equipment_id = @ar, " +
                "legs_equipment_id = @l, cape_equipment_id = @c, saved_at = @s where account_id = @a and id = @id",
                connection, transaction))
            {
                command.Parameters.AddWithValue("h", (int)equipmentIds[0]);
                command.Parameters.AddWithValue("t", (int)equipmentIds[1]);
                command.Parameters.AddWithValue("ar", (int)equipmentIds[2]);
                command.Parameters.AddWithValue("l", (int)equipmentIds[3]);
                command.Parameters.AddWithValue("c", (int)equipmentIds[4]);
                command.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
                command.Parameters.AddWithValue("a", identity.AccountId);
                command.Parameters.AddWithValue("id", identity.CharacterId);
                command.ExecuteNonQuery();
            }
            return ReadCharacter(connection, transaction, identity.AccountId, identity.CharacterId, forUpdate: false);
        });
    }

    /// <summary>The side table, made once per storage (a purchase or a Wardrobe change before any read needs it).</summary>
    private void EnsureOwnedGearTable()
    {
        if (_ownedGearTable)
            return;
        Run((connection, transaction) =>
        {
            using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
            {
                hold.Parameters.AddWithValue("key", OwnedGearTableLockKey);
                hold.ExecuteNonQuery();
            }
            using (var make = new NpgsqlCommand(OwnedGearTable, connection, transaction))
                make.ExecuteNonQuery();
            return 0;
        });
        _ownedGearTable = true;
    }

    private bool OwnedGearTableExists(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        if (_ownedGearTable)
            return true;
        using var command = new NpgsqlCommand("select to_regclass('owned_gear') is not null", connection, transaction);
        if (command.ExecuteScalar() is not true)
            return false;
        _ownedGearTable = true;
        return true;
    }

    /// <summary>The character's owned rows in the order they were added; none while the table does not exist.</summary>
    private List<OwnedGearPiece> ReadOwnedGear(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        var owned = new List<OwnedGearPiece>();
        if (!OwnedGearTableExists(connection, transaction))
            return owned;
        using var command = new NpgsqlCommand(
            "select catalog_id from owned_gear where character_id = @c order by added", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            if (id <= 0 || id >= ClientGearCatalog.GroupCount * 10_000)
                throw new InvalidDataException($"Character {characterId}'s owned gear holds catalog id {id}.");
            owned.Add(new OwnedGearPiece((byte)(id / 10_000), (ushort)id));
        }
        return owned;
    }

    private static void AddOwnedGear(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, ushort id)
    {
        using var command = new NpgsqlCommand(
            "insert into owned_gear (character_id, catalog_id) values (@c, @g) on conflict (character_id, catalog_id) do nothing",
            connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("g", (int)id);
        command.ExecuteNonQuery();
    }
}
