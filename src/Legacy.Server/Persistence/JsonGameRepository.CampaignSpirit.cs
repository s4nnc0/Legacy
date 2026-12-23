using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The Spirit of a Campaign battle in the save of its record (<see cref="CampaignSpiritStore"/>).</summary>
public sealed partial class JsonGameRepository
{
    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed) =>
        RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated, flaskUpgrades,
            honor, elapsed, 0, out _);

    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit)
    {
        var recorded = RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated,
            flaskUpgrades, honor, elapsed, spirit, out var grant);
        CampaignSpiritStore.Log("JSON", characterId, battleKey, grant);
        return recorded;
    }

    /// <summary>Under <c>_gate</c>, without saving: one Spirit for the character.</summary>
    private SpiritGrant GrantSpiritLocked(Character character, ushort item)
    {
        RequireSupportedEconomyRevision();
        var records = (_state.CharacterEconomies ?? []).Where(entry => entry is not null).ToList();
        var record = records.FirstOrDefault(entry => entry.AccountId == character.AccountId && entry.CharacterId == character.Id &&
            entry.CharacterCreatedAt == character.CreatedAt);
        var economy = record is not null ? Snapshot(record)
            : ProgressionRules.Retail ? Game.Scenario.RetailSheet.Economy : CharacterEconomy.Starting;
        var held = economy.QuantityOf(item);
        if (CampaignSpiritStore.Refusal(item, held, economy.OccupiedItemTypes) is { } refusal)
            return new SpiritGrant(refusal, item, held);
        var quantity = Math.Max(held, Math.Min(held + 1, SpiritCampaign.StackMaximumOf(item)));
        if (quantity == held)
            return new SpiritGrant(SpiritGrantKind.StackFull, item, held);
        List<ItemStackRecord> items = [.. economy.Items.Where(stack => stack.ItemId != item)
            .Select(stack => new ItemStackRecord(stack.ItemId, stack.Quantity)), new ItemStackRecord(item, quantity)];
        items.Sort((left, right) => left.ItemId.CompareTo(right.ItemId));
        records.RemoveAll(entry => entry.AccountId == character.AccountId && entry.CharacterId == character.Id);
        records.Add(new CharacterEconomyRecord(character.AccountId, character.Id, character.CreatedAt, economy.Gold, items, economy.LegacyPoints));
        _state.CharacterEconomies = records;
        _state.EconomyRevision = CurrentEconomyRevision;
        return new SpiritGrant(SpiritGrantKind.Given, item, quantity);
    }
}
