using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : ICharacterEconomyRepository
{
    private const int CurrentEconomyRevision = 1;

    private sealed record ItemStackRecord(ushort ItemId, int Quantity);

    // Keyed by the character's creation time as well, so a reused character id never inherits a balance.
    private sealed record CharacterEconomyRecord(
        int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, long Gold, List<ItemStackRecord> Items,
        long? LegacyPoints = null);

    private sealed partial class State
    {
        public int? EconomyRevision { get; set; }
        public List<CharacterEconomyRecord>? CharacterEconomies { get; set; }
    }

    public CharacterEconomy? GetEconomy(int accountId, int characterId)
    {
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            return character is null ? null : EconomyOf(character);
        }
    }

    public ItemPurchaseResult PurchaseItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity) =>
        Purchase(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity, legacyPoints: false);

    public ItemPurchaseResult PurchaseItemsWithLegacyPoints(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity) =>
        Purchase(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity, legacyPoints: true);

    private ItemPurchaseResult Purchase(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity, bool legacyPoints)
    {
        ArgumentNullException.ThrowIfNull(lines);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId &&
                item.Id == characterId && item.CreatedAt == characterCreatedAt);
            if (character is null) return new(ItemPurchaseOutcome.UnknownCharacter, null);
            var current = EconomyOf(character);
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
            if (total > (legacyPoints ? current.LegacyPoints : current.Gold)) return new(shortfall, current);

            var items = current.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList();
            foreach (var line in lines)
            {
                var index = items.FindIndex(item => item.ItemId == line.ItemId);
                if (index < 0) items.Add(new(line.ItemId, line.Quantity));
                else items[index] = items[index] with { Quantity = items[index].Quantity + line.Quantity };
            }
            items.Sort((left, right) => left.ItemId.CompareTo(right.ItemId));
            var record = legacyPoints
                ? new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, current.Gold, items, current.LegacyPoints - total)
                : new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, current.Gold - total, items, current.LegacyPoints);
            Commit(record);
            if (TestWalletPolicy.Full) return new(ItemPurchaseOutcome.Purchased, TestWalletPolicy.Read(Snapshot(record))); else
            return new(ItemPurchaseOutcome.Purchased, Snapshot(record));
        }
    }

    public ItemSaleResult SellItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemSaleLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId &&
                item.Id == characterId && item.CreatedAt == characterCreatedAt);
            if (character is null) return new(ItemSaleOutcome.UnknownCharacter, null);
            var current = EconomyOf(character);
            if (lines.Count == 0 || lines.Select(line => line.ItemId).Distinct().Count() != lines.Count ||
                lines.Any(line => line.ItemId == 0 || line.Quantity <= 0 || line.UnitPrice < 0))
                return new(ItemSaleOutcome.InventoryChanged, current);
            if (lines.Any(line => current.QuantityOf(line.ItemId) < line.Quantity))
                return new(ItemSaleOutcome.NotEnoughItems, current);
            long gold;
            try { gold = checked(current.Gold + lines.Sum(line => checked(line.UnitPrice * line.Quantity))); }
            catch (OverflowException) { return new(ItemSaleOutcome.InventoryChanged, current); }
            if (gold > CharacterEconomy.MaximumGold) return new(ItemSaleOutcome.InventoryChanged, current);

            var items = current.Items
                .Select(item => new ItemStackRecord(item.ItemId,
                    item.Quantity - (lines.FirstOrDefault(line => line.ItemId == item.ItemId)?.Quantity ?? 0)))
                .Where(item => item.Quantity > 0)
                .ToList();
            var record = new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, gold, items, current.LegacyPoints);
            Commit(record);
            return new(ItemSaleOutcome.Sold, Snapshot(record));
        }
    }

    private void Commit(CharacterEconomyRecord record)
    {
        var previousRecords = _state.CharacterEconomies;
        var previousRevision = _state.EconomyRevision;
        try
        {
            _state.CharacterEconomies = (previousRecords ?? []).Where(item => item is not null &&
                (item.AccountId != record.AccountId || item.CharacterId != record.CharacterId)).ToList();
            _state.CharacterEconomies.Add(record);
            _state.EconomyRevision = CurrentEconomyRevision;
            Save();
        }
        catch
        {
            _state.CharacterEconomies = previousRecords;
            _state.EconomyRevision = previousRevision;
            throw;
        }
    }

    private CharacterEconomy EconomyOf(Character character)
    {
        var record = _state.CharacterEconomies?.FirstOrDefault(item => item is not null &&
            item.AccountId == character.AccountId && item.CharacterId == character.Id &&
            item.CharacterCreatedAt == character.CreatedAt);
        if (Legacy.Server.Configuration.ProgressionRules.Retail) return record is null ? Legacy.Server.Game.Scenario.RetailSheet.Economy : Snapshot(record); else
        if (TestWalletPolicy.Full) return TestWalletPolicy.Read(record is null ? CharacterEconomy.Starting : Snapshot(record)); else
        return record is null ? CharacterEconomy.Starting : Snapshot(record);
    }

    private static CharacterEconomy Snapshot(CharacterEconomyRecord record) =>
        new(record.Gold, Array.AsReadOnly((record.Items ?? []).Where(item => item is not null && item.Quantity > 0)
            .Select(item => new ItemStack(item.ItemId, item.Quantity)).ToArray()))
        {
            LegacyPoints = record.LegacyPoints ?? CharacterEconomy.StartingLegacyPoints,
        };

    private void RequireSupportedEconomyRevision()
    {
        if (_state.EconomyRevision is < 0 or > CurrentEconomyRevision)
            throw new InvalidDataException($"Unsupported economy revision {_state.EconomyRevision}.");
    }
}
