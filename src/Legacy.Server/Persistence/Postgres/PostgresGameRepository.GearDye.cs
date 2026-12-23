using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository
{
    internal GearDyeResult ApplyGearDye(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant, long gold = 0)
    {
        GearDyeStore.Check(catalogId, expected, updated, taken, grant);
        GearCraftStore.CheckGold(gold);
        EnsureGearCraftTable();
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return new GearDyeResult(GearCraftOutcome.UnknownCharacter, null, null, false);
            var economy = ReadEconomy(connection, transaction, characterId);
            var lines = ReadGearCrafts(connection, transaction, accountId, characterId);
            var current = lines.FirstOrDefault(line => line.CatalogId == catalogId);
            if (current != expected)
                return new GearDyeResult(GearCraftOutcome.Changed, current, economy, false);
            if (gold > economy.Gold)
                return new GearDyeResult(GearCraftOutcome.InsufficientGold, current, economy, false);
            if (taken.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new GearDyeResult(GearCraftOutcome.NotEnoughItems, current, economy, false);
            if (updated is not null && current is null && lines.Count >= GearCraftStore.MaximumLines)
                return new GearDyeResult(GearCraftOutcome.Full, current, economy, false);

            var items = GearDyeStore.ItemsAfter(economy, taken, grant, out var granted);
            WriteEconomy(connection, transaction, characterId, economy.Gold - gold, economy.LegacyPoints, items);
            if (updated is not null)
                WriteGearCraft(connection, transaction, characterId, updated);
            TouchCharacter(connection, transaction, characterId);
            return new GearDyeResult(GearCraftOutcome.Applied, updated ?? current, ReadEconomy(connection, transaction, characterId), granted);
        });
    }

    /// <summary>
    /// Every saved colour with its character's creation time: a row of <c>gear_crafts</c> whose colour is one of the client's colours 1..3.
    /// </summary>
    internal IReadOnlyList<GearColourLine> GearColours() => Read((connection, transaction) =>
    {
        if (!GearCraftTableExists(connection, transaction))
            return (IReadOnlyList<GearColourLine>)[];
        using var command = new NpgsqlCommand(
            "select g.character_id, c.created_at, g.catalog_id, g.colour from gear_crafts g join characters c on c.id = g.character_id " +
            "where g.colour between 1 and 3 order by g.character_id, g.catalog_id", connection, transaction);
        using var reader = command.ExecuteReader();
        var colours = new List<GearColourLine>();
        while (reader.Read())
            colours.Add(new GearColourLine(reader.GetInt32(0), ReadTime(reader, 1), checked((ushort)reader.GetInt32(2)),
                checked((byte)reader.GetInt16(3))));
        return colours;
    });
}
