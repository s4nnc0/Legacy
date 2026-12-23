using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>The personal domestic skills' experience under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
public static class DomesticGains
{
    /// <summary>The highest domestic level.</summary>
    public const byte MaximumLevel = ProgressSnapshot.MaximumDomesticLevel;

    /// <summary>The experience a level needs to reach the next, for 0..149.</summary>
    public static int Need(byte level) => level switch
    {
        < 50 => 2 * (level + 5),
        < 90 => 4 * (level - 22),
        < 100 => 6 * (level - 90) + 274,
        < 150 => 12 * (level - 100) + 340,
        _ => throw new ArgumentOutOfRangeException(nameof(level), "The domestic levels end at 120."),
    };

    /// <summary>The five skills after <paramref name="gains"/> (five values, or none: unchanged).</summary>
    public static IReadOnlyList<DomesticSkill> Apply(IReadOnlyList<DomesticSkill> skills, IReadOnlyList<byte> gains)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(gains);
        if (gains.Count == 0)
            return skills;
        Check(gains);
        var result = new DomesticSkill[CharacterProgress.DomesticSkills];
        for (var index = 0; index < result.Length; index++)
        {
            var skill = index < skills.Count && skills[index] is { } known ? known : new DomesticSkill(0, 0, 0);
            result[index] = Add(skill, gains[index]);
        }
        return Array.AsReadOnly(result);
    }

    /// <summary>The five skills before <paramref name="gains"/> were added.</summary>
    public static IReadOnlyList<DomesticSkill> Before(IReadOnlyList<DomesticSkill> skills, IReadOnlyList<byte> gains)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(gains);
        if (gains.Count == 0)
            return skills;
        Check(gains);
        var result = new DomesticSkill[CharacterProgress.DomesticSkills];
        for (var index = 0; index < result.Length; index++)
        {
            var skill = index < skills.Count && skills[index] is { } known ? known : new DomesticSkill(0, 0, 0);
            var level = Math.Min(skill.Level, MaximumLevel);
            var experience = skill.Experience - gains[index];
            while (experience < 0 && level > 0)
            {
                level--;
                experience += Need((byte)level);
            }
            result[index] = skill with { Level = (byte)level, Experience = (ushort)Math.Max(0, experience) };
        }
        return Array.AsReadOnly(result);
    }

    private static DomesticSkill Add(DomesticSkill skill, byte gain)
    {
        var level = Math.Min(skill.Level, MaximumLevel);
        if (level >= MaximumLevel)
            return skill with { Level = MaximumLevel, Experience = 0 };
        var experience = skill.Experience + gain;
        while (level < MaximumLevel && experience >= Need((byte)level))
        {
            experience -= Need((byte)level);
            level++;
        }
        return skill with { Level = (byte)level, Experience = (ushort)(level >= MaximumLevel ? 0 : experience) };
    }

    private static void Check(IReadOnlyList<byte> gains)
    {
        if (gains.Count != CharacterProgress.DomesticSkills)
            throw new ArgumentException($"The domestic gains are {CharacterProgress.DomesticSkills} values (Commerce, Distribution, Military, Technology, Peace).", nameof(gains));
    }
}
