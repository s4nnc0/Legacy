using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The Life bar of every NPC in a Confront (<see cref="NpcBarsTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static NpcBarsTestingRule _npcBarsRule = NpcBarsTestingRule.Raw;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseNpcBarsRule(NpcBarsTestingRule rule) => _npcBarsRule = rule;

    public static NpcBarsTestingRule NpcBarsRule => _npcBarsRule;

    public const ushort ClientLifeCap = 1600;

    /// <summary>Hook: the client's base Life of a prototype (null: the battle's layouts and world).</summary>
    internal Func<ushort, ushort?>? ClientBaseLife { get; set; }

    private readonly Dictionary<ushort, ushort> _clientBase = [];

    private ushort ClientBaseOf(ushort prototype)
    {
        if (_clientBase.TryGetValue(prototype, out var known))
            return known;
        var life = ClientBaseLife?.Invoke(prototype) is { } seam ? seam : NpcClientLife.BaseOf(Rules.Layouts, prototype);
        if (_clientBase.Count < 1024)
            _clientBase[prototype] = life;
        return life;
    }

    /// <summary>The Life to send for a role outside the short bars: in proportion to the client's maximum when above it.</summary>
    private ushort ProportionalLife(ushort role, CampaignNpcSource source, ushort remaining)
    {
        if (_npcBarsRule == NpcBarsTestingRule.Proportional && ArenaBattleCodec.IsStrongholdArena(Rules)) { } else
        if (_npcBarsRule != NpcBarsTestingRule.Proportional || !ArenaBattleCodec.HasOfficerLife(Rules))
            return remaining;
        var baseLife = ClientBaseOf(source.Prototype);
        if (baseLife == 0)
            return remaining;
        var clientMaximum = NpcClientLife.MaximumOf(baseLife, _npcs.IsClientLeader(role));
        return OfficerLifeBars.Shown(remaining, _npcs.MaximumOf(role), clientMaximum);
    }
}
