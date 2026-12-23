using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static NpcHitTestingRule _npcHitRule = NpcHitTestingRule.Sixteenth;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseNpcHitRule(NpcHitTestingRule rule) => _npcHitRule = rule;

    public static NpcHitTestingRule NpcHitRule => _npcHitRule;

    /// <summary>Under <see cref="NpcHitTestingRule.Retail"/>: the share of the Life maximum without the gear's Life a hit takes.</summary>
    public const int RetailNpcHitDivisor = 40;

    private readonly NpcHitTestingRule _npcHit = _npcHitRule;

    /// <summary>The player whose NPC hit <see cref="Scaled"/> computes next (-1: none) and the NPC role that hits.</summary>
    private int _npcHitFor = -1;
    private ushort _npcHitRole;

    private bool NpcHitRetail => _npcHit == NpcHitTestingRule.Retail;

    private void MarkNpcHit(int target, ushort role)
    {
        _npcHitFor = target;
        _npcHitRole = role;
    }

    private int MarkedNpcHit(int target)
    {
        _npcHitFor = -1;
        return NpcHitBase(_npcHit, Rules.Mode, IsGarrisonRole(_npcHitRole), _maximum[target], GearOf(target).Life);
    }

    /// <summary>The role belongs to a base garrison's group (<see cref="AiOf"/>).</summary>
    private bool IsGarrisonRole(ushort role) => _npcs.SourceOfRole(role) is { } source && AiOf(source) == GroupAi.Garrison;

    /// <summary>The battle modes whose troops take the retail share: Arena (16), Mock Confront (0), Melee Confront (1).</summary>
    internal static bool RetailNpcHitMode(byte mode) =>
        mode == PvpKind.Arena.BattleMode || mode == PvpKind.Mock.BattleMode || mode == PvpKind.Melee.BattleMode;

    /// <summary>An NPC's hit before Defense Up and the floor of 1.</summary>
    internal static int NpcHitBase(NpcHitTestingRule rule, byte mode, bool garrison, int maximum, int gearLife) =>
        rule == NpcHitTestingRule.Retail && RetailNpcHitMode(mode) && !garrison
            ? Math.Max(RetailNpcHitDivisor, maximum - gearLife) / RetailNpcHitDivisor
            : Math.Max(NpcDamageDivisor, maximum - gearLife) / NpcDamageDivisor;

    /// <summary>The start line of the rule (one per role).</summary>
    public static string NpcHitStartLine(NpcHitTestingRule rule) => rule == NpcHitTestingRule.Retail
        ? "NPC hit damage: Retail (in the Arena, the Mock and the Melee Confront an NPC's hit on a player takes a fortieth of the " +
          "Life maximum without the gear's Life, a base garrison's a sixteenth; Defense Up halves it, at least 1)."
        : $"NPC hit damage: {rule} (an NPC's hit on a player takes a sixteenth of the Life maximum without the gear's Life).";
}
