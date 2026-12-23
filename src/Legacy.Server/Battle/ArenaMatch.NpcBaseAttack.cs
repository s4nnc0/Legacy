using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private int _npcBaseTrace;
    private const int NpcBaseTraceLines = 60;

    /// <summary>The damage of a player's hit on an NPC or a lieutenant, with its own base's Attack under TableNpc.</summary>
    private ushort DamageToNpc(int attacker, ushort role)
    {
        var damage = DamageToNpcBeforeBase(attacker, role);
        if (_baseStatsRule != BaseStatsTestingRule.TableNpc || damage == 0 || OwnBaseWithUrns(attacker) is not { } mine)
            return DefendedNpcDamage(role, damage);
        var percent = BattleBaseElements.StatPercents(BaseElement(mine.Home.Index), mine.Home.IsSupply, Tier).Attack * mine.Intact / UrnsPerBase;
        if (percent <= 0)
            return DefendedNpcDamage(role, damage);
        var raised = (ushort)Math.Min(ushort.MaxValue, damage + damage * percent / 100);
        if (_npcBaseTrace++ < NpcBaseTraceLines)
            ConsoleLog.Info($"Arena match {Id}: p{attacker} -> NPC role {role}: Attack +{percent}% (base {mine.Home.Index}, " +
                $"{mine.Intact}/4 urns), damage {damage} -> {raised}.");
        return DefendedNpcDamage(role, raised);
    }
}
