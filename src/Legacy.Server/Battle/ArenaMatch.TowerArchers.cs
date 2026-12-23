using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The archers on a fallen tower fall with it: event 7 (after event 37 with 0) of every live member to every client, as for any NPC fall.
/// </summary>
public sealed partial class ArenaMatch
{
    private void DefeatArchersOn(BattleBaseStructure tower, Dictionary<long, List<byte[]>> outbound)
    {
        var roles = _npcs.DefeatTowerGuards(tower.Base, tower.ActionX / 50, tower.ActionZ / 50, _clock(), out var objectId);
        if (objectId == 0)
            return;
        foreach (var role in roles)
            BroadcastNpc(role, 0, true, outbound, objectId);
        ForgetTargets(roles, outbound);
        ForgetOwners(roles);
        ConsoleLog.Info($"Arena match {Id}: tower {tower.Tower} of base {tower.Base} fell: its archers (object {objectId}) fall with it " +
            $"({roles.Count} live role(s)).");
    }
}
