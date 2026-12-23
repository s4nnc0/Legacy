using Legacy.Server.Game;
using Legacy.Server.World;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository
{
    internal FurniturePurchaseStore.Result BuyFurniture(int account, int characterId, DateTimeOffset created,
        Scene house, ushort template) => Run((connection, transaction) =>
    {
        var character = ReadCharacter(connection, transaction, account, characterId, forUpdate: true);
        if (character is null || character.CreatedAt != created)
            return new FurniturePurchaseStore.Result(FurniturePurchaseStore.Status.UnknownCharacter, null);
        var economy = ReadEconomy(connection, transaction, characterId);
        if (!CityFurnitureCatalog.Valid(template) || house.Kind != SceneKind.House)
            return new FurniturePurchaseStore.Result(FurniturePurchaseStore.Status.Invalid, economy);
        var rows = HouseForgeFurniture.RowsOf(character, house);
        if (CityFurnitureCatalog.NewStoredRow(rows, template, CityFurnitureCatalog.HouseLimit(house)) is not { } added)
            return new FurniturePurchaseStore.Result(FurniturePurchaseStore.Status.Full, economy);
        if (economy.LegacyPoints < CityFurnitureCatalog.Price)
            return new FurniturePurchaseStore.Result(FurniturePurchaseStore.Status.NoAP, economy);

        // Character row locked above; seed the existing default layout only for a character that has never persisted its own furniture.
        Touched(characterId);
        using (var owner = new NpgsqlCommand(
            "update characters set house_furniture_owned = true, saved_at = @s where account_id = @a and id = @c",
            connection, transaction))
        {
            owner.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
            owner.Parameters.AddWithValue("a", account);
            owner.Parameters.AddWithValue("c", characterId);
            owner.ExecuteNonQuery();
        }
        if (character.HouseFurniture is null)
            foreach (var row in SnapshotHouseFurniture(rows))
                WriteFurniture(connection, transaction, characterId, row);
        WriteFurniture(connection, transaction, characterId, added);
        WriteEconomy(connection, transaction, characterId, economy.Gold,
            economy.LegacyPoints - CityFurnitureCatalog.Price,
            economy.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
        return new FurniturePurchaseStore.Result(FurniturePurchaseStore.Status.Purchased,
            ReadEconomy(connection, transaction, characterId));
    });
}
