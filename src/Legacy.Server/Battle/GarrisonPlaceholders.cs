using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// Unit 0 of every melee garrison, the base commander (prototype 166 at the base centre, <see cref="CampaignGarrisons"/>), is a
/// placeholder.
/// </summary>
public static class GarrisonPlaceholders
{
    private static BaseCommanderTestingRule _rule = BaseCommanderTestingRule.Spawn;

    /// <summary>The rule of every battle launched afterwards (set once at start).</summary>
    public static void Use(BaseCommanderTestingRule rule) => _rule = rule;

    public static BaseCommanderTestingRule Rule => _rule;

    public static bool IsPlaceholder(CampaignNpcSource source) =>
        source.Role == CampaignUnitRole.Commander && source.Base >= 0 && source.Prototype == CampaignGarrisons.CommanderPrototype;

    /// <summary>The sources that are materialized: all of them with <see cref="BaseCommanderTestingRule.Spawn"/>.</summary>
    public static IReadOnlyList<CampaignNpcSource> Materialized(IReadOnlyList<CampaignNpcSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (_rule == BaseCommanderTestingRule.Spawn)
            return sources;
        var kept = new List<CampaignNpcSource>(sources.Count);
        foreach (var source in sources)
            if (!IsPlaceholder(source))
                kept.Add(source);
        return kept;
    }
}
