using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>One authored NPC group of a melee layout as event 29 materializes it.</summary>
public sealed record CampaignNpcGroup(CampaignMeleeObject Object, byte LeaderRole, IReadOnlyList<byte> SubordinateRoles,
    ushort LeaderHealth, ushort SubordinateHealth)
{
    public byte Team => Object.Team;
    public ushort CombinedHealth => (ushort)(LeaderHealth + SubordinateRoles.Count * SubordinateHealth);

    public bool Equals(CampaignNpcGroup? other) =>
        other is not null && Object == other.Object && LeaderRole == other.LeaderRole &&
        SubordinateRoles.SequenceEqual(other.SubordinateRoles) && LeaderHealth == other.LeaderHealth &&
        SubordinateHealth == other.SubordinateHealth;

    public override int GetHashCode() => HashCode.Combine(Object, LeaderRole);
}

/// <summary>
/// The NPC groups a Campaign battle can hold: the field groups of the authored layout and the garrisons of the bases
/// (<see cref="CampaignGarrisons"/>).
/// </summary>
public static class CampaignNpcPlanner
{
    public const byte FirstNpcRole = CampaignBattlePlan.ParticipantCount;
    public const byte LastRole = 127;
    public const ushort LeaderHealth = TutorialStageCodec.InitialHealth;
    private const int MaximumGroup = 9;

    public static (ushort Leader, ushort Subordinate) HealthOf(CampaignMeleePrototype prototype)
    {
        ArgumentNullException.ThrowIfNull(prototype);
        var leader = prototype.Type switch
        {
            // Dedicated solo practice Lu Bu (unused template 104); use the authored Life.
            _ when prototype.Id == 104 && prototype.GroupSize == 1 && prototype.BaseHealth is > 0 and <= 1600 => prototype.BaseHealth,
            3 => (ushort)1600,
            7 => (ushort)1200,
            _ when prototype.GroupSize == 1 => (ushort)1600,
            _ => (ushort)600,
        };
        return (leader, (ushort)Math.Max(1, 3 * prototype.BaseHealth / 4));
    }

    /// <summary>The field groups of layout entry map * 8 + variant.</summary>
    public static IReadOnlyList<CampaignNpcSource> FieldGroups(CampaignMeleeLayouts layouts, byte map, byte variant)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        if (!layouts.TryGetObjects(map, variant, out var objects))
            return [];
        var sources = new List<CampaignNpcSource>();
        foreach (var item in objects)
        {
            if (item.Placeholder || item.ObjectId >= 768 ||
                !layouts.TryGetPrototype(item.Prototype, out var prototype) ||
                prototype.Type is not (2 or 3 or 8) || prototype.GroupSize is < 1 or > MaximumGroup)
                continue;
            var (leader, subordinate) = HealthOf(prototype);
            sources.Add(new CampaignNpcSource(item.ObjectId, item.Prototype, item.X, item.Z, item.Heading, item.Team,
                prototype.GroupSize, leader, subordinate, -1, -1,
                prototype.Type == 8 ? CampaignUnitRole.Soldier : CampaignUnitRole.Field));
        }
        return sources;
    }

    /// <summary>Every NPC group of the battle: the field groups, then the garrisons.</summary>
    public static IReadOnlyList<CampaignNpcSource> Plan(CampaignMeleeLayouts layouts, byte map, byte variant,
        IReadOnlyList<CampaignMeleeBase> bases)
        => PlanCore(layouts, map, variant, bases, false);

    /// <summary>Only Arena materializes the additional practice officer on Gate and Cursed Mountain.</summary>
    public static IReadOnlyList<CampaignNpcSource> PlanArena(CampaignMeleeLayouts layouts, byte map, byte variant,
        IReadOnlyList<CampaignMeleeBase> bases)
        => PlanCore(layouts, map, variant, bases, map is 1 or 13);

    private static IReadOnlyList<CampaignNpcSource> PlanCore(CampaignMeleeLayouts layouts, byte map, byte variant,
        IReadOnlyList<CampaignMeleeBase> bases, bool practice)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        var field = FieldGroups(layouts, map, variant);
        if (!practice)
            field = field.Where(source => source.Prototype != 104).ToArray();
        if (!layouts.TryGetObjects(map, variant, out var objects))
            return field;
        return [.. field, .. CampaignGarrisons.Build(layouts, bases, objects.Select(item => item.ObjectId))];
    }
}
