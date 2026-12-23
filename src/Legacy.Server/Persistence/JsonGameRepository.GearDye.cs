using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository
{
    internal GearDyeResult ApplyGearDye(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant, long gold = 0)
    {
        GearDyeStore.Check(catalogId, expected, updated, taken, grant);
        GearCraftStore.CheckGold(gold);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId &&
                item.CreatedAt == characterCreatedAt);
            if (index < 0)
                return new(GearCraftOutcome.UnknownCharacter, null, null, false);
            var character = _state.Characters[index];
            var economy = EconomyOf(character);
            var lines = LinesOf(character);
            var current = lines.FirstOrDefault(line => line.CatalogId == catalogId);
            if (current != expected)
                return new(GearCraftOutcome.Changed, current, economy, false);
            if (gold > economy.Gold)
                return new(GearCraftOutcome.InsufficientGold, current, economy, false);
            if (taken.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new(GearCraftOutcome.NotEnoughItems, current, economy, false);
            var next = updated is null
                ? lines
                : [.. lines.Where(line => line.CatalogId != catalogId).Append(updated).OrderBy(line => line.CatalogId)];
            if (next.Length > GearCraftStore.MaximumLines && next.Length > lines.Length)
                return new(GearCraftOutcome.Full, current, economy, false);

            var items = GearDyeStore.ItemsAfter(economy, taken, grant, out var granted)
                .Where(item => item.Value > 0)
                .OrderBy(item => item.Key)
                .Select(item => new ItemStackRecord(item.Key, item.Value))
                .ToList();
            var record = new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, economy.Gold - gold, items, economy.LegacyPoints);
            var previousEconomies = _state.CharacterEconomies;
            var previousRevision = _state.EconomyRevision;
            var previousCrafts = _state.GearCrafts;
            try
            {
                _state.Characters[index] = character with { SavedAt = CurrentUnixTimeSeconds() };
                _state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                    (item.AccountId != accountId || item.CharacterId != characterId)).Append(record).ToList();
                _state.EconomyRevision = CurrentEconomyRevision;
                if (updated is not null)
                    _state.GearCrafts = (previousCrafts ?? []).Where(item => item is not null &&
                            (item.AccountId != accountId || item.CharacterId != characterId))
                        .Append(new GearCraftRecord(accountId, characterId, characterCreatedAt, [.. next])).ToList();
                Save();
            }
            catch
            {
                _state.Characters[index] = character;
                _state.CharacterEconomies = previousEconomies;
                _state.EconomyRevision = previousRevision;
                _state.GearCrafts = previousCrafts;
                throw;
            }
            var after = Snapshot(record);
            return new(GearCraftOutcome.Applied, updated ?? current, TestWalletPolicy.Full ? TestWalletPolicy.Read(after) : after, granted);
        }
    }

    /// <summary>Every saved colour of a character that still exists (same id and creation time).</summary>
    internal IReadOnlyList<GearColourLine> GearColours()
    {
        lock (_gate)
        {
            var colours = new List<GearColourLine>();
            foreach (var character in _state.Characters)
                foreach (var line in LinesOf(character))
                    if (line.Colour != 0)
                        colours.Add(new GearColourLine(character.Id, character.CreatedAt, line.CatalogId, line.Colour));
            return [.. colours.OrderBy(line => line.CharacterId).ThenBy(line => line.CatalogId)];
        }
    }
}
