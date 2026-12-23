using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The Loom's lines of the JSON storage (<see cref="GearCraftStore"/>).</summary>
public sealed partial class JsonGameRepository
{
    private sealed record GearCraftRecord(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, List<GearCraftLine> Lines);

    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GearCraftRecord>? GearCrafts { get; set; }
    }

    internal IReadOnlyList<GearCraftLine> GearCraftsOf(int accountId, int characterId)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            return character is null ? [] : LinesOf(character);
        }
    }

    private GearCraftLine[] LinesOf(Character character) =>
        _state.GearCrafts?.FirstOrDefault(item => item is not null && item.AccountId == character.AccountId &&
                item.CharacterId == character.Id && item.CharacterCreatedAt == character.CreatedAt)?.Lines is { } lines
            ? [.. lines.Where(line => line is not null).OrderBy(line => line.CatalogId)]
            : [];

    internal GearCraftResult ApplyGearCraft(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, long gold = 0)
    {
        GearCraftStore.Check(catalogId, expected, updated, taken);
        GearCraftStore.CheckGold(gold);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId &&
                item.CreatedAt == characterCreatedAt);
            if (index < 0)
                return new(GearCraftOutcome.UnknownCharacter, null, null);
            var character = _state.Characters[index];
            var economy = EconomyOf(character);
            var lines = LinesOf(character);
            var current = lines.FirstOrDefault(line => line.CatalogId == catalogId);
            if (current != expected)
                return new(GearCraftOutcome.Changed, current, economy);
            if (gold > economy.Gold)
                return new(GearCraftOutcome.InsufficientGold, current, economy);
            if (taken.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new(GearCraftOutcome.NotEnoughItems, current, economy);
            var next = updated is null
                ? lines
                : [.. lines.Where(line => line.CatalogId != catalogId).Append(updated).OrderBy(line => line.CatalogId)];
            if (next.Length > GearCraftStore.MaximumLines && next.Length > lines.Length)
                return new(GearCraftOutcome.Full, current, economy);

            var items = economy.Items
                .Select(item => new ItemStackRecord(item.ItemId,
                    item.Quantity - (taken.FirstOrDefault(used => used.ItemId == item.ItemId)?.Quantity ?? 0)))
                .Where(item => item.Quantity > 0)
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
            return new(GearCraftOutcome.Applied, updated ?? current, TestWalletPolicy.Full ? TestWalletPolicy.Read(after) : after);
        }
    }
}
