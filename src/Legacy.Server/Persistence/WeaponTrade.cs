using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed record WeaponTrade(IReadOnlyList<int> Remove, IReadOnlyList<WeaponTradeCopy> Add, long Gold, int Capacity);

/// <summary>A fresh copy of a catalog row (temper capacity by rank, every other byte 0).</summary>
public readonly record struct WeaponTradeCopy(ushort CatalogId, byte Rank);

public enum WeaponTradeOutcome
{
    Done,
    UnknownCharacter,
    /// <summary>A copy to remove is not the character's (sold or discarded already), or the trade names a copy twice.</summary>
    WeaponGone,
    /// <summary>A copy to remove is the equipped one.</summary>
    WeaponEquipped,
    ArmoryFull,
    InsufficientGold,
    /// <summary>The gold would pass <see cref="CharacterEconomy.MaximumGold"/>.</summary>
    GoldCeiling,
}

/// <summary>The outcome, the character and the wallet afterwards (as they were when refused), and the copies added.</summary>
public sealed record WeaponTradeResult(WeaponTradeOutcome Outcome, Character? Character, CharacterEconomy? Economy,
    IReadOnlyList<WeaponInstance> Added);

/// <summary>The decision both storages take for a trade, on the character and wallet read in the trade's own lock.</summary>
public static class WeaponTradeChecks
{
    /// <summary>
    /// Throws for a trade no caller builds: null lists, a fresh copy of catalog id 0 or of a rank above 5, a capacity below 1.
    /// </summary>
    public static void Validate(WeaponTrade trade)
    {
        ArgumentNullException.ThrowIfNull(trade);
        ArgumentNullException.ThrowIfNull(trade.Remove);
        ArgumentNullException.ThrowIfNull(trade.Add);
        if (trade.Add.Any(copy => copy.CatalogId == 0 || copy.Rank > 5) || trade.Capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(trade));
    }

    /// <summary>Null when the trade can be saved, else the refusal.</summary>
    public static WeaponTradeOutcome? Refusal(Character character, CharacterEconomy economy, WeaponTrade trade)
    {
        if (trade.Remove.Distinct().Count() != trade.Remove.Count ||
            trade.Remove.Any(id => character.Weapons.All(weapon => weapon.Id != id)))
            return WeaponTradeOutcome.WeaponGone;
        if (trade.Remove.Contains(character.EquippedWeaponInstanceId))
            return WeaponTradeOutcome.WeaponEquipped;
        if (trade.Add.Count > 0 && character.Weapons.Count - trade.Remove.Count + trade.Add.Count > trade.Capacity)
            return WeaponTradeOutcome.ArmoryFull;
        var gold = economy.Gold + trade.Gold;
        if (gold < 0)
            return WeaponTradeOutcome.InsufficientGold;
        if (gold > CharacterEconomy.MaximumGold)
            return WeaponTradeOutcome.GoldCeiling;
        return null;
    }
}
