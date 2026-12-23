using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>What one weapon service takes: gold, Legacy Points and item stacks (gems 1..5, Ore 174, jewels 595..597).</summary>
public sealed record WeaponServiceCharge(long Gold, long LegacyPoints, IReadOnlyList<ItemStack> Items);

public enum WeaponServiceOutcome
{
    Applied,
    UnknownCharacter,
    WeaponGone,
    WeaponChanged,
    InsufficientGold,
    InsufficientLegacyPoints,
    NotEnoughItems,
    /// <summary>
    /// Only under <see cref="Configuration.ArsenalTemperTestingRule.Keep"/>: the copy is the testing-arsenal copy and the character already
    /// holds the Armory's 4 weapons, so it could not become the character's own; nothing is charged.
    /// </summary>
    ArmoryFull,
}

/// <summary>The outcome, the copy and the economy after it.</summary>
public sealed record WeaponServiceResult(WeaponServiceOutcome Outcome, WeaponInstance? Weapon, CharacterEconomy? Economy,
    bool ArsenalCopyKept = false);

/// <summary>A Blacksmith or Forge service: one weapon copy changes and its price is paid, all or nothing.</summary>
public interface IWeaponServiceRepository
{
    WeaponServiceResult ApplyWeaponService(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        WeaponInstance expected, WeaponInstance updated, WeaponServiceCharge charge);
}

internal static class WeaponServiceChecks
{
    public static void Validate(WeaponInstance expected, WeaponInstance updated, WeaponServiceCharge charge)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(charge);
        ArgumentNullException.ThrowIfNull(charge.Items);
        if (Game.WeaponGrade.IsGrade(expected, updated)) Game.WeaponGrade.Check(expected, updated); else
        if (updated.Id != expected.Id || updated.CatalogId != expected.CatalogId)
            throw new ArgumentException("A weapon service keeps the copy's id and catalog id.", nameof(updated));
        updated.Validate();
        if (charge.Gold < 0 || charge.LegacyPoints < 0 || charge.Items.Any(item => item is null || item.ItemId == 0 || item.Quantity <= 0) ||
            charge.Items.Select(item => item.ItemId).Distinct().Count() != charge.Items.Count)
            throw new ArgumentException("A charge is non-negative, with distinct items of positive quantity.", nameof(charge));
    }
}
