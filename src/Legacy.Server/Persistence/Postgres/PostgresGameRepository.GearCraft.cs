using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The Loom's lines of the PostgreSQL storage (<see cref="GearCraftStore"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The advisory lock the side table is made under ("LOOMGEAR").</summary>
    private const long GearCraftTableLockKey = 0x4C4F4F4D47454152;

    private const string GearCraftTable = """
        create table if not exists gear_crafts (
            character_id integer not null references characters (id) on delete cascade,
            catalog_id integer not null,
            colour smallint not null,
            element_type smallint not null,
            element_level smallint not null,
            elemental_bars smallint not null,
            primary key (character_id, catalog_id)
        );
        """;

    private const string GearCraftColumns = "g.catalog_id, g.colour, g.element_type, g.element_level, g.elemental_bars";

    private volatile bool _gearCraftTable;

    internal IReadOnlyList<GearCraftLine> GearCraftsOf(int accountId, int characterId) => Read((connection, transaction) =>
        GearCraftTableExists(connection, transaction)
            ? ReadGearCrafts(connection, transaction, accountId, characterId)
            : (IReadOnlyList<GearCraftLine>)[]);

    internal GearCraftResult ApplyGearCraft(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, long gold = 0)
    {
        GearCraftStore.Check(catalogId, expected, updated, taken);
        GearCraftStore.CheckGold(gold);
        EnsureGearCraftTable();
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return new GearCraftResult(GearCraftOutcome.UnknownCharacter, null, null);
            var economy = ReadEconomy(connection, transaction, characterId);
            var lines = ReadGearCrafts(connection, transaction, accountId, characterId);
            var current = lines.FirstOrDefault(line => line.CatalogId == catalogId);
            if (current != expected)
                return new GearCraftResult(GearCraftOutcome.Changed, current, economy);
            if (gold > economy.Gold)
                return new GearCraftResult(GearCraftOutcome.InsufficientGold, current, economy);
            if (taken.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new GearCraftResult(GearCraftOutcome.NotEnoughItems, current, economy);
            if (updated is not null && current is null && lines.Count >= GearCraftStore.MaximumLines)
                return new GearCraftResult(GearCraftOutcome.Full, current, economy);

            var items = economy.Items.ToDictionary(item => item.ItemId,
                item => item.Quantity - (taken.FirstOrDefault(used => used.ItemId == item.ItemId)?.Quantity ?? 0));
            WriteEconomy(connection, transaction, characterId, economy.Gold - gold, economy.LegacyPoints, items);
            if (updated is not null)
                WriteGearCraft(connection, transaction, characterId, updated);
            TouchCharacter(connection, transaction, characterId);
            return new GearCraftResult(GearCraftOutcome.Applied, updated ?? current, ReadEconomy(connection, transaction, characterId));
        });
    }

    /// <summary>The side table, made once per storage (an attempt before any read needs it).</summary>
    private void EnsureGearCraftTable()
    {
        if (_gearCraftTable)
            return;
        Run((connection, transaction) =>
        {
            using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
            {
                hold.Parameters.AddWithValue("key", GearCraftTableLockKey);
                hold.ExecuteNonQuery();
            }
            using (var make = new NpgsqlCommand(GearCraftTable, connection, transaction))
                make.ExecuteNonQuery();
            return 0;
        });
        _gearCraftTable = true;
    }

    private bool GearCraftTableExists(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        if (_gearCraftTable)
            return true;
        using var command = new NpgsqlCommand("select to_regclass('gear_crafts') is not null", connection, transaction);
        if (command.ExecuteScalar() is not true)
            return false;
        _gearCraftTable = true;
        return true;
    }

    private static List<GearCraftLine> ReadGearCrafts(NpgsqlConnection connection, NpgsqlTransaction transaction, int accountId,
        int characterId)
    {
        using var command = new NpgsqlCommand(
            $"select {GearCraftColumns} from gear_crafts g join characters c on c.id = g.character_id " +
            "where c.account_id = @a and c.id = @c order by g.catalog_id", connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        using var reader = command.ExecuteReader();
        var lines = new List<GearCraftLine>();
        while (reader.Read())
            lines.Add(new GearCraftLine(checked((ushort)reader.GetInt32(0)), checked((byte)reader.GetInt16(1)),
                checked((byte)reader.GetInt16(2)), checked((byte)reader.GetInt16(3)), checked((byte)reader.GetInt16(4))).Validate());
        return lines;
    }

    private static void WriteGearCraft(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, GearCraftLine line)
    {
        Touched(characterId);
        using var command = new NpgsqlCommand(
            "insert into gear_crafts (character_id, catalog_id, colour, element_type, element_level, elemental_bars) " +
            "values (@c, @g, @colour, @type, @level, @bars) on conflict (character_id, catalog_id) do update set " +
            "colour = excluded.colour, element_type = excluded.element_type, element_level = excluded.element_level, " +
            "elemental_bars = excluded.elemental_bars", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("g", (int)line.CatalogId);
        command.Parameters.AddWithValue("colour", (short)line.Colour);
        command.Parameters.AddWithValue("type", (short)line.ElementType);
        command.Parameters.AddWithValue("level", (short)line.ElementLevel);
        command.Parameters.AddWithValue("bars", (short)line.Bars);
        command.ExecuteNonQuery();
    }
}
