using Legacy.Server.Battle;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>Native home Chi (454): stone mapping, progress and the movement special.</summary>
public static class ForgeChiRules
{
    public const ushort RainDrop = 595, LapisLazuli = 596, PointedCrystal = 597;
    public static IReadOnlyList<ushort> Stones { get; } = [RainDrop, LapisLazuli, PointedCrystal];
    // Applies to Forge Chi, Max Temper and Max Temper Repair.
    public static readonly int SpeedSpecialChance = 100;
    public const int GrowthPerAttempt = 90;
    public const uint ClientGrowthOffset = 90;

    public static byte NextSpeed(WeaponInstance saved) =>
        saved.ChiSpeedBonus < WeaponInstance.MaximumChiSpeedBonus &&
        (SpeedSpecialChance == 100 || Random.Shared.Next(100) < SpeedSpecialChance)
            ? (byte)(saved.ChiSpeedBonus + 1) : saved.ChiSpeedBonus;

    // These are the additional native Chi gates, not replacements for the normal lock, status, capacity, gem and material checks.
    public static bool CanMaxTemper(WeaponInstance saved) =>
        saved.ChiType != 0 && saved.ChiLevel != 0 && saved.ChiDegraded && !saved.IsLocked;

    public static bool CanMaxRepair(WeaponInstance saved, WeaponInstance shown) =>
        saved.ChiType != 0 && saved.ChiLevel != 0 && saved.UsedTemperPoints > 0 &&
        !saved.IsLocked && (saved.ChiDegraded || shown.TemperDurability < WeaponInstance.MaximumDurability);

    public static WeaponInstance Restore(WeaponInstance saved) => saved with
    {
        ReservedC8 = 0,
        TemperDurability = WeaponInstance.MaximumDurability,
        ReservedC9 = NextSpeed(saved),
    };

    public static byte TypeOf(ushort stone) => stone switch
    {
        LapisLazuli => 1,
        PointedCrystal => 2,
        RainDrop => 3,
        _ => 0,
    };

    public static int OreFor(byte rank) => 5 + 2 * (rank + 1);

    // Keep Add Element's tiers unchanged; the native Chi formula has a separate tier >6 branch.
    public static byte TierOf(int template) => template == ForgeRules.MastersForgeTemplate
        ? (byte)7 : ForgeRules.TierOf(template);

    // Fixed 90 percentage points on every accepted action, not a success roll.
    public static int ProgressFor(byte rank, byte stars, byte technology, byte skill, byte tier) =>
        GrowthPerAttempt;

    public static bool TryAdvance(WeaponInstance saved, ushort stone, byte rank, byte technology, byte skill, byte tier,
        out WeaponInstance updated, out int gain)
    {
        updated = saved;
        gain = 0;
        var type = TypeOf(stone);
        if (type == 0 || tier == 0 || saved.IsLocked || (saved.ChiType == type && saved.ChiLevel >= WeaponInstance.MaximumChiLevel))
            return false;
        var same = saved.ChiType == type;
        var stars = same ? saved.ChiLevel : (byte)0;
        // Each star has a separate 100-point meter.
        var progress = same ? saved.StoredChiProgress : 0;
        gain = ProgressFor(rank, stars, technology, skill, tier);
        if (gain <= 0) return false;
        progress += gain;
        if (progress >= WeaponInstance.MaximumStoredChiProgress)
        {
            stars++;
            progress = stars == WeaponInstance.MaximumChiLevel ? WeaponInstance.MaximumStoredChiProgress : 0;
        }
        var speed = NextSpeed(saved);
        updated = (saved with
        {
            ChiType = type,
            ChiLevel = stars,
            StoredChiProgress = (byte)progress,
            ReservedC9 = speed,
            // Switching type resets the old Chi state (including deterioration).
            ReservedC8 = same ? saved.ReservedC8 : (byte)0,
            TemperDurability = !same && saved.ChiDegraded
                ? WeaponInstance.MaximumDurability : (byte)WeaponWear.DurabilityOf(saved),
        }).Validate();
        return true;
    }

    public static GearStatLine BattleBonus(WeaponInstance copy)
    {
        var speed = copy.ChiSpeedBonus;
        // The native degraded state supplies +1 instead of the full Chi stat table, and caps the effective movement special at +1 until
        // restored.
        if (copy.ChiDegraded) return new(1, 1, 1, 1, 1, Math.Min(1, (int)speed), 0);
        return (copy.ChiType, copy.ChiLevel) switch
        {
            (1, 1) => new(8, 8, 8, 8, 8, speed, 0),
            (1, 2) => new(15, 15, 15, 15, 15, speed, 0),
            (1, 3) => new(23, 23, 23, 23, 23, speed, 0),
            (2, 1) => new(12, 12, 5, 5, 6, speed, 0),
            (2, 2) => new(23, 23, 9, 9, 12, speed, 0),
            (2, 3) => new(30, 30, 15, 15, 23, speed, 0),
            (3, 1) => new(5, 5, 12, 12, 6, speed, 0),
            (3, 2) => new(9, 9, 23, 23, 12, speed, 0),
            (3, 3) => new(15, 15, 30, 30, 23, speed, 0),
            _ => new(0, 0, 0, 0, 0, speed, 0),
        };
    }
}
