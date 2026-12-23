using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>An NPC prototype's base Life as the client holds it.</summary>
public static class NpcClientLife
{
    public const ushort Cap = 1600;

    public static ushort BaseOf(CampaignMeleeLayouts? layouts, ushort prototype)
    {
        if (layouts is null || !layouts.TryGetPrototype(prototype, out var found))
            return 0;
        return prototype is >= 2 and <= 53 ? Math.Min(CampaignNpcPlanner.HealthOf(found).Leader, Cap) : found.BaseHealth;
    }

    /// <summary>The client's maximum of an event-29 leader (the base) or member (3 × base / 4, at least 1), cut at 1600.</summary>
    public static ushort MaximumOf(ushort baseLife, bool leader) =>
        (ushort)Math.Min(Cap, leader ? baseLife : Math.Max(1, 3 * baseLife / 4));
}
