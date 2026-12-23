using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>testing.specialGain: what a blue bar (a special upgrade, <see cref="BlacksmithSpecialChance"/>) adds.</summary>
public static class BlacksmithSpecialGain
{
    private static volatile SpecialGainTestingRule _rule = SpecialGainTestingRule.Off;

    public static SpecialGainTestingRule Rule => _rule;

    /// <summary>Whether the bars raise the upgrade values (<see cref="SpecialGainTestingRule.Rise"/>).</summary>
    public static bool Rises => _rule == SpecialGainTestingRule.Rise;

    /// <summary>The rule of every record afterwards (set once at start, both roles).</summary>
    public static void Use(SpecialGainTestingRule rule, TemperTestingRule temper)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.specialGain must be off or rise.");
        if (rule == SpecialGainTestingRule.Rise && temper == TemperTestingRule.Off)
            throw new InvalidDataException("testing.specialGain rise needs testing.temper copies or spread (the battle's weapon record).");
        _rule = rule;
    }

    /// <summary>The start line of testing.specialGain.</summary>
    public static string StartLine(SpecialGainTestingRule rule, TemperTestingRule temper) =>
        "Blacksmith special gain: " + (rule == SpecialGainTestingRule.Rise
            ? "rise (every blue bar of a stat adds 1 to its upgrade value: in each weapon record's A15 bytes 3..7, so the Weapon " +
              $"Info's ( n ) and the Grinding preview, and in the gains of the battle record a launch freezes under temper {temper}, " +
              "so each level of the stat in a battle; a copy whose five upgrade values are 0 shows its catalog's rises plus its " +
              "bars; nothing is saved)."
            : "off (the blue bars are shown only: neither the Weapon Info's ( n ) nor the battle reads them).");

    /// <summary>The copy as a weapon record shows it.</summary>
    public static WeaponInstance Shown(WeaponInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Span<byte> values = stackalloc byte[5];
        if (!(instance is { AttackTemperAdjustment: 0, DamageTemperAdjustment: 0, DefenseTemperAdjustment: 0, LifeTemperAdjustment: 0,
                MusouTemperAdjustment: 0 } && BattleWeaponStats.TryGetRises(instance.CatalogId, values)))
        {
            values[0] = instance.AttackTemperAdjustment;
            values[1] = instance.DamageTemperAdjustment;
            values[2] = instance.DefenseTemperAdjustment;
            values[3] = instance.LifeTemperAdjustment;
            values[4] = instance.MusouTemperAdjustment;
        }
        return instance with
        {
            AttackTemperAdjustment = Raised(values[0], instance.AttackSpecialUpgrade),
            DamageTemperAdjustment = Raised(values[1], instance.DamageSpecialUpgrade),
            DefenseTemperAdjustment = Raised(values[2], instance.DefenseSpecialUpgrade),
            LifeTemperAdjustment = Raised(values[3], instance.LifeSpecialUpgrade),
            MusouTemperAdjustment = Raised(values[4], instance.MusouSpecialUpgrade),
        };
    }

    /// <summary>
    /// The battle record of <paramref name="copy"/> with each gain plus that stat's bars, at most 255; the capacity and the caps stay.
    /// </summary>
    public static WeaponTemperRecord WithSpecials(WeaponTemperRecord record, WeaponInstance copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return record with
        {
            AttackGain = Raised(record.AttackGain, copy.AttackSpecialUpgrade),
            DamageGain = Raised(record.DamageGain, copy.DamageSpecialUpgrade),
            DefenseGain = Raised(record.DefenseGain, copy.DefenseSpecialUpgrade),
            LifeGain = Raised(record.LifeGain, copy.LifeSpecialUpgrade),
            MusouGain = Raised(record.MusouGain, copy.MusouSpecialUpgrade),
        };
    }

    /// <summary>The value plus the bars the client draws, at most 255.</summary>
    private static byte Raised(byte value, byte bars) =>
        (byte)Math.Min(byte.MaxValue, value + Math.Min(bars, WeaponInstance.MaximumSpecialUpgradePerStat));
}
