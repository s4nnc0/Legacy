using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.World;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository
{
    internal FurniturePurchaseStore.Result BuyFurniture(int account, int characterId, DateTimeOffset created,
        Scene house, ushort template)
    {
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(c => c.AccountId == account && c.Id == characterId && c.CreatedAt == created);
            if (index < 0)
                return new(FurniturePurchaseStore.Status.UnknownCharacter, null);
            var before = _state.Characters[index];
            var economy = EconomyOf(before);
            if (!CityFurnitureCatalog.Valid(template) || house.Kind != SceneKind.House)
                return new(FurniturePurchaseStore.Status.Invalid, economy);
            var rows = HouseForgeFurniture.RowsOf(before, house);
            if (CityFurnitureCatalog.NewStoredRow(rows, template, CityFurnitureCatalog.HouseLimit(house)) is not { } added)
                return new(FurniturePurchaseStore.Status.Full, economy);
            if (economy.LegacyPoints < CityFurnitureCatalog.Price)
                return new(FurniturePurchaseStore.Status.NoAP, economy);

            var updated = before with
            {
                HouseFurniture = Array.AsReadOnly(SnapshotHouseFurniture(rows.Append(added).ToArray())),
                SavedAt = CurrentUnixTimeSeconds(),
            };
            var record = new CharacterEconomyRecord(account, characterId, created, economy.Gold,
                economy.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList(),
                economy.LegacyPoints - CityFurnitureCatalog.Price);
            // Commit writes the whole JSON state once and restores the old economy if that write fails.
            _state.Characters[index] = updated;
            try { Commit(record); }
            catch
            {
                _state.Characters[index] = before;
                throw;
            }
            return new(FurniturePurchaseStore.Status.Purchased, EconomyOf(updated));
        }
    }
}
