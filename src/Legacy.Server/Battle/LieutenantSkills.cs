using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The 25 lieutenant skills in the client's order.</summary>
public enum LieutenantSkill : byte
{
    Inferno, Glacier, Slice, Gale, Blitz,
    Flame, Freeze, Stream, Tornado, Flash,
    Fury, IronWall, Lethargy, Stun, Heal,
    Weaken, Empower, Vision, Earthquake, Assist,
    Awe, Rally, Stealth, Confuse, Rage,
}

/// <summary>The lieutenant's skills as the client holds and casts them.</summary>
public static class LieutenantSkills
{
    public const ushort FirstAttack = 0xA6;
    public const int Count = 25;
    public const byte HighestValue = 100;

    /// <summary>
    /// The time a cast holds a lasting skill, unless testing.lieutenantBuffs is withdraw: what the client writes into its HUD table a cast
    /// and never ends a skill with.
    /// </summary>
    public static readonly TimeSpan CastDuration = TimeSpan.FromMilliseconds(0x2710);

    public const int HealLife = 50;

    private static LieutenantSkillsTestingRule _rule = LieutenantSkillsTestingRule.Off;

    /// <summary>The rule (set once at start).</summary>
    public static void Use(LieutenantSkillsTestingRule rule) => _rule = rule;

    public static LieutenantSkillsTestingRule Rule => _rule;

    /// <summary>The block byte of a skill at a rank 1..4.</summary>
    public static byte Value(LieutenantSkill skill, int rank = 1) => (byte)(1 + (int)skill * 4 + Math.Clamp(rank, 1, 4) - 1);

    public static bool TryKind(byte value, out LieutenantSkill skill)
    {
        skill = default;
        if (value is 0 or > HighestValue)
            return false;
        skill = (LieutenantSkill)((value - 1) / 4);
        return true;
    }

    public static bool TryKindOfAttack(ushort attack, out LieutenantSkill skill)
    {
        skill = (LieutenantSkill)(attack - FirstAttack);
        return attack is >= FirstAttack and < FirstAttack + Count;
    }

    /// <summary>The skill lands on the caster's own side, not on the other.</summary>
    public static bool ForAllies(LieutenantSkill skill) => skill is >= LieutenantSkill.Flame and <= LieutenantSkill.IronWall or
        LieutenantSkill.Heal or LieutenantSkill.Empower or LieutenantSkill.Vision or LieutenantSkill.Assist or LieutenantSkill.Rally or
        LieutenantSkill.Rage;

    /// <summary>The skill is an attack that takes Life.</summary>
    public static bool Damages(LieutenantSkill skill) => skill is <= LieutenantSkill.Blitz or LieutenantSkill.Earthquake;

    /// <summary>
    /// The element Flame, Freeze, Stream, Tornado and Flash add to (1 fire, 2 ice, 3 vorpal, 4 wind, 5 lightning); 0 for the others.
    /// </summary>
    public static int ElementOf(LieutenantSkill skill) =>
        skill is >= LieutenantSkill.Flame and <= LieutenantSkill.Flash ? skill - LieutenantSkill.Flame + 1 : 0;

    public static (LieutenantSkill First, LieutenantSkill Second, LieutenantSkill Third)? OfCatalog(byte index) => index switch
    {
        1 => (LieutenantSkill.IronWall, LieutenantSkill.Empower, LieutenantSkill.Freeze),
        2 => (LieutenantSkill.Heal, LieutenantSkill.Rage, LieutenantSkill.Assist),
        3 => (LieutenantSkill.Fury, LieutenantSkill.Awe, LieutenantSkill.Weaken),
        4 => (LieutenantSkill.Inferno, LieutenantSkill.Flame, LieutenantSkill.Weaken),
        5 => (LieutenantSkill.Gale, LieutenantSkill.Tornado, LieutenantSkill.Stealth),
        6 => (LieutenantSkill.Earthquake, LieutenantSkill.Slice, LieutenantSkill.Stream),
        7 => (LieutenantSkill.Heal, LieutenantSkill.Assist, LieutenantSkill.Rally),
        8 => (LieutenantSkill.Blitz, LieutenantSkill.Flash, LieutenantSkill.Confuse),
        9 => (LieutenantSkill.Glacier, LieutenantSkill.Freeze, LieutenantSkill.Vision),
        10 => (LieutenantSkill.Stun, LieutenantSkill.Lethargy, LieutenantSkill.Rage),
        _ => null,
    };

    public const int CatalogRank = 3;

    /// <summary>The entry with its skills under the rule; unchanged when the rule is off or the index has none.</summary>
    public static LieutenantEntry WithSkills(LieutenantEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_rule != LieutenantSkillsTestingRule.Table || OfCatalog(entry.Index) is not { } skills)
            return entry;
        return entry with
        {
            FirstSkill = Value(skills.First, CatalogRank),
            SecondSkill = Value(skills.Second, CatalogRank),
            ThirdSkill = Value(skills.Third, CatalogRank),
        };
    }

    /// <summary>The slot 0..2 that holds the skill, or −1.</summary>
    public static int SlotOf(LieutenantEntry? entry, LieutenantSkill skill)
    {
        if (entry is null)
            return -1;
        ReadOnlySpan<byte> slots = [entry.FirstSkill, entry.SecondSkill, entry.ThirdSkill];
        for (var slot = 0; slot < slots.Length; slot++)
            if (TryKind(slots[slot], out var held) && held == skill)
                return slot;
        return -1;
    }
}
