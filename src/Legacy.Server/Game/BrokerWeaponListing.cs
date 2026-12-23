using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary><see cref="BrokerWeaponsTestingRule"/>: the rows of the Broker's List Weapons panel.</summary>
public static class BrokerWeaponListing
{
    private static volatile BrokerWeaponsTestingRule _rule = BrokerWeaponsTestingRule.ReleasedOnly;

    public static BrokerWeaponsTestingRule Rule => _rule;

    public static bool ListsEveryCopy => _rule == BrokerWeaponsTestingRule.EveryCopy;

    public static void Use(BrokerWeaponsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.brokerWeapons has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    /// <summary>
    /// Every saved copy, the equipped one first, then by id; a copy of an unreleased catalog row (table 4 byte 27 = 0) is listed with its
    /// row, which the client reads only for Weapon Info.
    /// </summary>
    public static IReadOnlyList<ArmoryRosterEntry> Rows(Character character, ClientWeaponCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(catalog);
        var rows = new List<ArmoryRosterEntry>(ClientWeaponCatalog.ArmoryStorageCapacity);
        var ids = new HashSet<int>();
        var skipped = new List<string>();
        foreach (var copy in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            if (!ids.Add(copy.Id))
            {
                skipped.Add($"#{copy.Id} (repeated id)");
                continue;
            }
            if (ArmorySlots.Active) { if (rows.Count == ArmorySlots.Capacity) { skipped.Add($"#{copy.Id} (over {ArmorySlots.Capacity})"); continue; } } else
            if (rows.Count == ClientWeaponCatalog.ArmoryStorageCapacity)
            {
                skipped.Add($"#{copy.Id} (over {ClientWeaponCatalog.ArmoryStorageCapacity})");
                continue;
            }
            if (!catalog.TryGet(copy.CatalogId, out var definition))
            {
                skipped.Add($"#{copy.Id} (catalog {copy.CatalogId} unknown)");
                continue;
            }
            try
            {
                copy.Validate();
                var shown = definition.IsReleased ? definition : definition with { Availability = 1 };
                var entry = new ArmoryRosterEntry(WeaponUsageRule.Project(copy), shown);
                ArmoryWireCodec.BuildRecord(1, entry);
                rows.Add(entry);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        if (skipped.Count > 0)
            ConsoleLog.Info($"Broker List Weapons of character {character.Id} ({character.Name}): {rows.Count} listed, " +
                $"left out {string.Join(", ", skipped)}.");
        return rows;
    }
}
