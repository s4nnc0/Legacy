using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

public static class WeaponTemperFill
{
    public static TemperFillTestingRule Rule { get; private set; } = TemperFillTestingRule.Off;

    public static bool On => Rule == TemperFillTestingRule.Capacity;

    public static void Use(TemperFillTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.temperFill must be off or capacity.");
        Rule = rule;
    }

    /// <summary>The rule's start line; under capacity it names a temper rule other than spread as no effect.</summary>
    public static string StartLine(TemperFillTestingRule rule, TemperTestingRule temper) => $"Temper fill: {rule} (" +
        (rule == TemperFillTestingRule.Capacity
            ? "under temper spread a copy with part of its temper capacity used fights with, and Weapon Info shows, its saved levels " +
              "and the rest of its capacity on top of them, one level at a time in the order Life, Musou, Attack, Damage, Defense " +
              "while the cost 1, 3, 6, 10, 15 fits, at most 5 a stat; nothing is saved, the Blacksmith lists, prices and raises the " +
              "saved levels" + (temper == TemperTestingRule.Spread ? "" : $"; no effect: temper is {temper}")
            : "a partly tempered copy fights with, and Weapon Info shows, its saved levels only") + ").";

    public static (byte Life, byte Musou, byte Attack, byte Damage, byte Defense) Levels(WeaponInstance copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        Span<byte> levels = stackalloc byte[]
        {
            copy.LifeTemperLevel, copy.MusouTemperLevel, copy.AttackTemperLevel, copy.DamageTemperLevel, copy.DefenseTemperLevel,
        };
        var used = copy.UsedTemperPoints;
        for (var raised = true; raised;)
        {
            raised = false;
            for (var k = 0; k < levels.Length; k++)
            {
                var next = levels[k] + 1;
                if (next > WeaponTemperRecord.MaximumLevel || used + next > copy.MaximumTemperCapacity)
                    continue;
                used += next;
                levels[k] = (byte)next;
                raised = true;
            }
        }
        return (levels[0], levels[1], levels[2], levels[3], levels[4]);
    }

    public static WeaponTemperRecord Apply(WeaponTemperRecord record, WeaponInstance copy)
    {
        var (life, musou, attack, damage, defense) = Levels(copy);
        return record.WithCaps(life, musou, attack, damage, defense);
    }

    public static WeaponInstance Project(WeaponInstance projected, WeaponInstance saved)
    {
        ArgumentNullException.ThrowIfNull(projected);
        var (life, musou, attack, damage, defense) = Levels(saved);
        return projected with
        {
            LifeTemperLevel = life,
            MusouTemperLevel = musou,
            AttackTemperLevel = attack,
            DamageTemperLevel = damage,
            DefenseTemperLevel = defense,
        };
    }
}
