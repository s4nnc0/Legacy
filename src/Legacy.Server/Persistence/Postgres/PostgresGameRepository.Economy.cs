using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>Gold, Legacy Points and items (<c>character_economy</c>, <c>character_items</c>).</summary>
public sealed partial class PostgresGameRepository : ICharacterEconomyRepository, ICharacterAppearanceRepository
{
    public CharacterEconomy? GetEconomy(int accountId, int characterId) => Read((connection, transaction) =>
        LockCharacter(connection, transaction, accountId, characterId, null, forUpdate: false) is null
            ? null
            : ReadEconomy(connection, transaction, characterId));

    public ItemPurchaseResult PurchaseItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity) =>
        Purchase(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity, legacyPoints: false);

    public ItemPurchaseResult PurchaseItemsWithLegacyPoints(int accountId, int characterId,
        DateTimeOffset characterCreatedAt, IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity) =>
        Purchase(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity, legacyPoints: true);

    private ItemPurchaseResult Purchase(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity, bool legacyPoints)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return new ItemPurchaseResult(ItemPurchaseOutcome.UnknownCharacter, null);
            var current = ReadEconomy(connection, transaction, characterId);
            if (lines.Count == 0 || lines.Select(line => line.ItemId).Distinct().Count() != lines.Count ||
                lines.Any(line => line.ItemId == 0 || line.Quantity <= 0 || line.UnitPrice <= 0 || line.StackMaximum <= 0))
                return new(ItemPurchaseOutcome.InventoryChanged, current);
            if (lines.Any(line => (long)current.QuantityOf(line.ItemId) + line.Quantity > line.StackMaximum))
                return new(ItemPurchaseOutcome.StackLimit, current);
            if (current.OccupiedItemTypes + lines.Count(line => current.QuantityOf(line.ItemId) == 0) > itemTypeCapacity)
                return new(ItemPurchaseOutcome.InventoryChanged, current);
            var shortfall = legacyPoints ? ItemPurchaseOutcome.InsufficientLegacyPoints : ItemPurchaseOutcome.InsufficientGold;
            long total;
            try { total = lines.Sum(line => checked(line.UnitPrice * line.Quantity)); }
            catch (OverflowException) { return new(shortfall, current); }
            if (total > (legacyPoints ? current.LegacyPoints : current.Gold))
                return new(shortfall, current);

            var items = current.Items.ToDictionary(item => item.ItemId, item => item.Quantity);
            foreach (var line in lines)
                items[line.ItemId] = items.GetValueOrDefault(line.ItemId) + line.Quantity;
            var gold = legacyPoints ? current.Gold : current.Gold - total;
            var points = legacyPoints ? current.LegacyPoints - total : current.LegacyPoints;
            WriteEconomy(connection, transaction, characterId, gold, points, items);
            return new(ItemPurchaseOutcome.Purchased, ReadEconomy(connection, transaction, characterId));
        });
    }

    public ItemSaleResult SellItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemSaleLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return new ItemSaleResult(ItemSaleOutcome.UnknownCharacter, null);
            var current = ReadEconomy(connection, transaction, characterId);
            if (lines.Count == 0 || lines.Select(line => line.ItemId).Distinct().Count() != lines.Count ||
                lines.Any(line => line.ItemId == 0 || line.Quantity <= 0 || line.UnitPrice < 0))
                return new(ItemSaleOutcome.InventoryChanged, current);
            if (lines.Any(line => current.QuantityOf(line.ItemId) < line.Quantity))
                return new(ItemSaleOutcome.NotEnoughItems, current);
            long gold;
            try { gold = checked(current.Gold + lines.Sum(line => checked(line.UnitPrice * line.Quantity))); }
            catch (OverflowException) { return new(ItemSaleOutcome.InventoryChanged, current); }
            if (gold > CharacterEconomy.MaximumGold)
                return new(ItemSaleOutcome.InventoryChanged, current);

            var items = current.Items.ToDictionary(item => item.ItemId,
                item => item.Quantity - (lines.FirstOrDefault(line => line.ItemId == item.ItemId)?.Quantity ?? 0));
            WriteEconomy(connection, transaction, characterId, gold, current.LegacyPoints, items);
            return new(ItemSaleOutcome.Sold, ReadEconomy(connection, transaction, characterId));
        });
    }

    public AppearanceChangeResult ChangeAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        AppearanceChange change, long legacyPointCost, bool saveForMakeUp)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentOutOfRangeException.ThrowIfNegative(legacyPointCost);
        return Run((connection, transaction) =>
        {
            var previous = ReadCharacters(connection, transaction, "c.account_id = @a and c.id = @c", accountId,
                characterId, forUpdate: true).FirstOrDefault();
            if (previous is null || previous.CreatedAt != characterCreatedAt)
                return new AppearanceChangeResult(AppearanceChangeOutcome.UnknownCharacter, null, null);
            var economy = ReadEconomy(connection, transaction, characterId);
            if (legacyPointCost > economy.LegacyPoints)
                return new(AppearanceChangeOutcome.InsufficientLegacyPoints, previous, economy);

            Touched(characterId);
            using (var update = new NpgsqlCommand(
                "update characters set body_type = @b, face = @f, hairstyle = @h, personality = @p, skin_color = @sk, " +
                "hair_color = @hc, eye_color = @ec, saved_at = @s where id = @c", connection, transaction))
            {
                var p = update.Parameters;
                p.AddWithValue("b", (short)change.BodyType);
                p.AddWithValue("f", change.Face);
                p.AddWithValue("h", change.Hairstyle);
                p.AddWithValue("p", (short)change.Personality);
                p.AddWithValue("sk", change.SkinColor);
                p.AddWithValue("hc", change.HairColor);
                p.AddWithValue("ec", change.EyeColor);
                p.AddWithValue("s", (long)CurrentUnixTimeSeconds());
                p.AddWithValue("c", characterId);
                update.ExecuteNonQuery();
            }
            if (legacyPointCost > 0)
                WriteEconomy(connection, transaction, characterId, economy.Gold, economy.LegacyPoints - legacyPointCost,
                    economy.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
            if (saveForMakeUp)
            {
                using var saved = new NpgsqlCommand(
                    "insert into saved_appearances (character_id, body_type, face, hairstyle, personality, skin_color, " +
                    "hair_color, eye_color) values (@c, @b, @f, @h, @p, @sk, @hc, @ec) on conflict (character_id) do " +
                    "update set body_type = excluded.body_type, face = excluded.face, hairstyle = excluded.hairstyle, " +
                    "personality = excluded.personality, skin_color = excluded.skin_color, " +
                    "hair_color = excluded.hair_color, eye_color = excluded.eye_color", connection, transaction);
                var p = saved.Parameters;
                p.AddWithValue("c", characterId);
                p.AddWithValue("b", (short)previous.BodyType);
                p.AddWithValue("f", previous.Face);
                p.AddWithValue("h", previous.Hairstyle);
                p.AddWithValue("p", (short)previous.Personality);
                p.AddWithValue("sk", previous.SkinColor);
                p.AddWithValue("hc", previous.HairColor);
                p.AddWithValue("ec", previous.EyeColor);
                saved.ExecuteNonQuery();
            }
            return new(AppearanceChangeOutcome.Changed,
                ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false),
                ReadEconomy(connection, transaction, characterId));
        });
    }

    public AppearanceChange? GetSavedAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt) =>
        Read((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: false) is null)
                return null;
            using var command = new NpgsqlCommand(
                "select body_type, face, hairstyle, personality, skin_color, hair_color, eye_color " +
                "from saved_appearances where character_id = @c", connection, transaction);
            command.Parameters.AddWithValue("c", characterId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new AppearanceChange(checked((byte)reader.GetInt16(0)), reader.GetInt16(1), reader.GetInt16(2),
                    checked((byte)reader.GetInt16(3)), reader.GetInt16(4), reader.GetInt16(5), reader.GetInt16(6))
                : null;
        });

    private static DateTimeOffset? LockCharacter(NpgsqlConnection connection, NpgsqlTransaction transaction,
        int accountId, int characterId, DateTimeOffset? createdAt, bool forUpdate)
    {
        using var command = new NpgsqlCommand(
            "select created_at from characters where account_id = @a and id = @c" + (forUpdate ? " for update" : ""),
            connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var stored = ReadTime(reader, 0);
        return createdAt is { } expected && expected != stored ? null : stored;
    }

    private static CharacterEconomy ReadEconomy(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        long? gold = null;
        long points = CharacterEconomy.StartingLegacyPoints;
        using (var command = new NpgsqlCommand(
            "select gold, legacy_points from character_economy where character_id = @c", connection, transaction))
        {
            command.Parameters.AddWithValue("c", characterId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
                (gold, points) = (reader.GetInt64(0), reader.GetInt64(1));
        }
        if (gold is null && TestWalletPolicy.Full) return TestWalletPolicy.Read(CharacterEconomy.Starting); else
        if (gold is null)
            return CharacterEconomy.Starting;
        var items = new List<ItemStack>();
        using (var command = new NpgsqlCommand(
            "select item_id, quantity from character_items where character_id = @c order by item_id", connection, transaction))
        {
            command.Parameters.AddWithValue("c", characterId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                items.Add(new ItemStack(checked((ushort)reader.GetInt32(0)), reader.GetInt32(1)));
        }
        if (TestWalletPolicy.Full) return TestWalletPolicy.Read(new CharacterEconomy(gold.Value, Array.AsReadOnly(items.ToArray())) { LegacyPoints = points }); else
        return new CharacterEconomy(gold.Value, Array.AsReadOnly(items.ToArray())) { LegacyPoints = points };
    }

    private static void WriteEconomy(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        long gold, long legacyPoints, IReadOnlyDictionary<ushort, int> items)
    {
        using (var upsert = new NpgsqlCommand(
            "insert into character_economy (character_id, gold, legacy_points) values (@c, @g, @p) " +
            "on conflict (character_id) do update set gold = excluded.gold, legacy_points = excluded.legacy_points",
            connection, transaction))
        {
            upsert.Parameters.AddWithValue("c", characterId);
            upsert.Parameters.AddWithValue("g", gold);
            upsert.Parameters.AddWithValue("p", legacyPoints);
            upsert.ExecuteNonQuery();
        }
        using (var clear = new NpgsqlCommand("delete from character_items where character_id = @c", connection, transaction))
        {
            clear.Parameters.AddWithValue("c", characterId);
            clear.ExecuteNonQuery();
        }
        foreach (var (itemId, quantity) in items.Where(item => item.Value > 0).OrderBy(item => item.Key))
        {
            using var insert = new NpgsqlCommand(
                "insert into character_items (character_id, item_id, quantity) values (@c, @i, @q)", connection, transaction);
            insert.Parameters.AddWithValue("c", characterId);
            insert.Parameters.AddWithValue("i", (int)itemId);
            insert.Parameters.AddWithValue("q", quantity);
            insert.ExecuteNonQuery();
        }
    }
}
