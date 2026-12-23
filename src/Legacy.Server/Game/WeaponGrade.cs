using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>
/// The one change of a copy's catalog id the weapon service takes: a Grinding of <see cref="BlacksmithGrinding"/> moves the copy to the
/// next id of its line.
/// </summary>
public static class WeaponGrade
{
    public const int LineLength = 6;

    public static int LineOf(ushort catalogId) => (catalogId - 1) / LineLength;

    /// <summary>True when Grinding is on and the service changes the copy's catalog id; <see cref="Check"/> then decides.</summary>
    public static bool IsGrade(WeaponInstance expected, WeaponInstance updated) =>
        BlacksmithGrinding.Rule != GrindingTestingRule.Off && updated.CatalogId != expected.CatalogId;

    /// <summary>Refuses anything but the same copy at the next catalog id of the same line.</summary>
    public static void Check(WeaponInstance expected, WeaponInstance updated)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(updated);
        if (updated.Id != expected.Id || expected.CatalogId == 0 || updated.CatalogId != expected.CatalogId + 1 ||
            LineOf(updated.CatalogId) != LineOf(expected.CatalogId))
            throw new ArgumentException("A Grinding keeps the copy's id and moves it to the next catalog id of its line.", nameof(updated));
    }

    /// <summary>The copy after a Grinding to <paramref name="newRank"/>.</summary>
    public static WeaponInstance Graded(WeaponInstance saved, byte newRank)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return saved with
        {
            CatalogId = checked((ushort)(saved.CatalogId + 1)),
            MaximumTemperCapacity = BlacksmithGrindingWireCodec.CapacityAfter(saved.MaximumTemperCapacity, newRank),
            Usage = WeaponUsageRule.SavedUsageFor(saved with { Usage = 0 }, saved.UsedModificationPoints),
        };
    }
}
