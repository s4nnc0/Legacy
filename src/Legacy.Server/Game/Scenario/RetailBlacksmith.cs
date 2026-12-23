using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The Blacksmith of a new character's way under <see cref="ProgressionTestingRule.Retail"/>: the services the client names for him, at the
/// prices the client computes or the panels show.
/// </summary>
public static class RetailBlacksmith
{
    /// <summary>The Blacksmith's services: Temper with its special upgrades, Modify, Repair, Remove Tempering and Activate.</summary>
    public const BlacksmithTestingRule Services = BlacksmithTestingRule.Temper | BlacksmithTestingRule.Specials |
        BlacksmithTestingRule.Modify | BlacksmithTestingRule.Repair | BlacksmithTestingRule.Remove | BlacksmithTestingRule.Activate;

    /// <summary>Modify ▸ Basic Value and Increase Value answered, as the client's type menu offers them.</summary>
    public const ModifyValuesTestingRule ModifyValues = ModifyValuesTestingRule.Retail;

    /// <summary>
    /// The Status a Blacksmith list carries: the character's stored one (24:130 + Status), 0 (Recruit) without a record or for a value
    /// beyond the client's 21 ranks.
    /// </summary>
    public static byte StatusOf(IGameRepository repository, int accountId, int characterId)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var status = CharacterProgressStore.Of(repository)?.GetProgress(accountId, characterId)?.Status ?? 0;
        return ProgressSnapshot.ShownStatus(status);
    }

    public static string? TemperRefusal(WeaponInstance saved, ushort stat, byte status)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var level = BlacksmithRules.LevelOf(saved, stat);
        return level >= WeaponInstance.MaximumTemperLevelPerStat || saved.IsLocked ||
               saved.UsedTemperPoints + level + 1 > saved.MaximumTemperCapacity ||
               !BlacksmithRules.StatusAllowsTemper(saved.CatalogId, status)
            ? $"copy #{saved.Id} stat {stat} level {level}, {saved.UsedTemperPoints}/{saved.MaximumTemperCapacity} points, locked " +
              $"{saved.IsLocked}, weapon level {BlacksmithRules.WeaponLevel(saved.CatalogId)}, Status {status} allows level " +
              $"{BlacksmithRules.HighestTemperableLevel(status)}"
            : null;
    }

    /// <summary>
    /// Whether a Temper of <paramref name="stat"/> grants a special upgrade: the stat below 4 bars and the roll below the chance.
    /// </summary>
    public static bool GrantsSpecial(WeaponInstance saved, ushort stat)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return BlacksmithRules.SpecialOf(saved, stat) < WeaponInstance.MaximumSpecialUpgradePerStat &&
               CityBlacksmith.SpecialRoll(CityBlacksmith.SpecialRange) < CityBlacksmith.SpecialChance;
    }

    /// <summary>The Blacksmith's rows past Temper.</summary>
    public static bool TryServices(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result) =>
        BlacksmithModify.TryProcess(session, packet, world, repository, weapons, out result) ||
        BlacksmithRepair.TryProcess(session, packet, world, repository, weapons, out result) ||
        RetailActivate.TryProcess(session, packet, world, repository, weapons, out result) ||
        BlacksmithRemove.TryProcess(session, packet, world, repository, weapons, out result);

    /// <summary>
    /// The start line of the Blacksmith under retail; <paramref name="rule"/> is the configuration's (none), not in force.
    /// </summary>
    public static string StartLine(BlacksmithTestingRule rule) =>
        $"Blacksmith: retail (testing.progression retail; the rule {rule} is not in force: Temper and Max Temper list the saved copies " +
        "with the character's own Status and raise one stat for the client's price, the Military discount 0, and L+1 gems, with " +
        $"special upgrades ({CityBlacksmith.SpecialChance}/{CityBlacksmith.SpecialRange}); Activate lists the copies, none locked; " +
        "Modify > Simple for gold and Detailed for Legacy Points, Basic and Increase Value, Emblem and Max Temper; Repair > Repair " +
        "Temper, Elemental Repair, Max Temper Repair; Remove Tempering for Legacy Points; no Expert Grinding, a Forge's row, and no " +
        "weapon for gold).";
}
