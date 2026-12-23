using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

/// <summary>The five tempered stats, numbered as the flask ring's upgrade types.</summary>
public enum TemperStat : byte
{
    Life = 10,
    Musou = 11,
    Attack = 12,
    Damage = 13,
    Defense = 14,
}

/// <summary>The eleven bytes that follow each participant's weapon id in the bootstrap world (world 0x12 + 13 × p).</summary>
public readonly record struct WeaponTemperRecord(
    byte AttackGain, byte DamageGain, byte DefenseGain, byte LifeGain, byte MusouGain,
    byte Capacity,
    byte MusouCap, byte DefenseCap, byte LifeCap, byte DamageCap, byte AttackCap)
{
    public const int Length = 11;

    /// <summary>The level at which the client stops.</summary>
    public const int MaximumLevel = WeaponInstance.MaximumTemperLevelPerStat;

    public bool IsEmpty => this == default;

    /// <summary>The cap of a stat (0 keeps the position a timed buffer).</summary>
    public byte CapOf(TemperStat stat) => stat switch
    {
        TemperStat.Life => LifeCap,
        TemperStat.Musou => MusouCap,
        TemperStat.Attack => AttackCap,
        TemperStat.Damage => DamageCap,
        TemperStat.Defense => DefenseCap,
        _ => 0,
    };

    /// <summary>What one level of a stat adds (Life and Musou also to their bars).</summary>
    public byte GainOf(TemperStat stat) => stat switch
    {
        TemperStat.Life => LifeGain,
        TemperStat.Musou => MusouGain,
        TemperStat.Attack => AttackGain,
        TemperStat.Damage => DamageGain,
        TemperStat.Defense => DefenseGain,
        _ => 0,
    };

    /// <summary>The bytes in world order.</summary>
    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < Length)
            throw new ArgumentException("The temper record needs eleven bytes.", nameof(destination));
        destination[0] = AttackGain;
        destination[1] = DamageGain;
        destination[2] = DefenseGain;
        destination[3] = LifeGain;
        destination[4] = MusouGain;
        destination[5] = Capacity;
        destination[6] = MusouCap;
        destination[7] = DefenseCap;
        destination[8] = LifeCap;
        destination[9] = DamageCap;
        destination[10] = AttackCap;
    }

    public byte[] ToArray()
    {
        var bytes = new byte[Length];
        WriteTo(bytes);
        return bytes;
    }

    /// <summary>The record of a weapon copy.</summary>
    public static WeaponTemperRecord From(WeaponInstance instance, ReadOnlySpan<byte> catalogRises = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var fallback = catalogRises.Length >= 5 &&
            instance is { AttackTemperAdjustment: 0, DamageTemperAdjustment: 0, DefenseTemperAdjustment: 0,
                LifeTemperAdjustment: 0, MusouTemperAdjustment: 0 };
        var rises = fallback ? catalogRises[..5].ToArray() : null;
        byte Gain(byte adjustment, sbyte delta, int k) =>
            (byte)Math.Clamp((rises is not null ? rises[k] : adjustment) + delta, 0, 255);
        return new WeaponTemperRecord(
            Gain(instance.AttackTemperAdjustment, instance.AttackIncreaseValueDelta, 0),
            Gain(instance.DamageTemperAdjustment, instance.DamageIncreaseValueDelta, 1),
            Gain(instance.DefenseTemperAdjustment, instance.DefenseIncreaseValueDelta, 2),
            Gain(instance.LifeTemperAdjustment, instance.LifeIncreaseValueDelta, 3),
            Gain(instance.MusouTemperAdjustment, instance.MusouIncreaseValueDelta, 4),
            instance.MaximumTemperCapacity,
            Level(instance.MusouTemperLevel),
            Level(instance.DefenseTemperLevel),
            Level(instance.LifeTemperLevel),
            Level(instance.DamageTemperLevel),
            Level(instance.AttackTemperLevel));
    }

    /// <summary>The same record with other caps (Musou, Defense, Life, Damage, Attack), each 0..5.</summary>
    public WeaponTemperRecord WithCaps(byte life, byte musou, byte attack, byte damage, byte defense) => this with
    {
        LifeCap = Level(life),
        MusouCap = Level(musou),
        AttackCap = Level(attack),
        DamageCap = Level(damage),
        DefenseCap = Level(defense),
    };

    public static (byte Life, byte Musou, byte Attack, byte Damage, byte Defense) SpreadCapacity(int capacity)
    {
        Span<byte> levels = stackalloc byte[5];
        var used = 0;
        for (var raised = true; raised;)
        {
            raised = false;
            for (var k = 0; k < 5; k++)
            {
                var next = levels[k] + 1;
                if (next > MaximumLevel || used + next > capacity)
                    continue;
                used += next;
                levels[k] = (byte)next;
                raised = true;
            }
        }
        return (levels[0], levels[1], levels[2], levels[3], levels[4]);
    }

    private static byte Level(byte level) => Math.Min(level, (byte)MaximumLevel);
}
