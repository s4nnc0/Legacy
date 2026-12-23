using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>How often the victim's client evaded an element by its gear.</summary>
public sealed partial class ArenaMatch
{
    private readonly int[] _resistKept = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _resistLost = new int[ArenaBattleCodec.RoleCount];
    private int _baselineKept;
    private int _baselineLost;

    /// <summary>Called for every reported hit on a player before the element is scored.</summary>
    private void CountGearEvasion(int attacker, int victim)
    {
        if (victim < 0 || ArenaProtocol.GearResistRule == GearResistTestingRule.Off || _reportedHit is not { } hit ||
            (hit.Flags & GuardCounterHitFlag) != 0)
            return;
        // A weapon imbue's bit 0 is the client's own activation roll, not gear.
        if (WeaponElementOn && ElementOf(attacker, hit, describe: false).Source == WeaponImbueSource) return;
        var (element, _, _) = ElementOf(attacker, hit, describe: false);
        if (element <= 0)
            return;
        var kept = (hit.Flags & ElementHitFlag) != 0;
        if ((Find(victim)?.Loadout?.Resist ?? GearResist.None).PiecesOf(element) > 0)
        {
            if (kept) _resistKept[victim]++;
            else _resistLost[victim]++;
        }
        else if (kept) _baselineKept++;
        else _baselineLost++;
    }

    internal (int Kept, int Lost) GearEvasionOf(int victim) { lock (_gate) return (_resistKept[victim], _resistLost[victim]); }

    private void LogGearEvasion()
    {
        if (ArenaProtocol.GearResistRule == GearResistTestingRule.Off)
            return;
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_resistKept[p] + _resistLost[p] == 0)
                continue;
            ConsoleLog.Info($"Arena match {Id}: p{p} gear resistance: {_resistLost[p]} of {_resistKept[p] + _resistLost[p]} element " +
                $"hits arrived without the element bit ({100 * _resistLost[p] / (_resistKept[p] + _resistLost[p])}%); the same " +
                $"moves on victims without that resistance: {_baselineLost} of {_baselineKept + _baselineLost}.");
        }
    }
}
