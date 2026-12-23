using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LieutenantCreditTestingRule _lieutenantCreditRule = LieutenantCreditTestingRule.None;
    private static NpcCreditTestingRule _npcCreditRule = NpcCreditTestingRule.None;

    /// <summary>The rules of every match created afterwards (set once at start).</summary>
    public static void UseKillCreditRules(LieutenantCreditTestingRule lieutenant, NpcCreditTestingRule npc) =>
        (_lieutenantCreditRule, _npcCreditRule) = (lieutenant, npc);

    public static LieutenantCreditTestingRule LieutenantCreditRule => _lieutenantCreditRule;

    public static NpcCreditTestingRule NpcCreditRule => _npcCreditRule;

    private readonly LieutenantCreditTestingRule _lieutenantCredit = _lieutenantCreditRule;
    private readonly NpcCreditTestingRule _npcCredit = _npcCreditRule;

    /// <summary>The layout object of the master's lieutenant (its companion row), or no attacker.</summary>
    internal ushort LieutenantObjectOf(int master)
    {
        lock (_gate)
            return master is >= 0 and < ArenaBattleCodec.RoleCount && _ltRow[master] is { } row ? row.ObjectId : ArenaBattleCodec.NoAttacker;
    }

    /// <summary>A lieutenant felled the target: under master, the master is credited (true).</summary>
    private bool CreditLieutenantFall(int target, ArenaParticipant struck, int master, Dictionary<long, List<byte[]>> outbound)
    {
        if (_lieutenantCredit != LieutenantCreditTestingRule.Master || Find(master) is not { } credited || credited.Team == struck.Team)
            return false;
        BroadcastLastAttacker(target, struck.Spawn.ObjectId, credited.Spawn.ObjectId, outbound);
        AuthorityLine($"lieutenant credit: p{target} fell to p{master}'s lieutenant; event 16 names p{master}'s object {credited.Spawn.ObjectId}.");
        PlayerDown(target, master, outbound);
        return true;
    }

    /// <summary>An NPC of a team felled the target: under team, its nearest player is credited (true).</summary>
    private bool CreditNpcFall(int target, ArenaParticipant struck, int team, ushort attackerRole, Dictionary<long, List<byte[]>> outbound)
    {
        if (_npcCredit != NpcCreditTestingRule.Team || team is not (0 or 1) || team == struck.Team)
            return false;
        var credited = -1;
        var best = long.MaxValue;
        foreach (var participant in Participants)
        {
            if (participant.Team != team || _gone[participant.Index] && !_stand[participant.Index])
                continue;
            var dx = (long)_positions[participant.Index].X - _positions[target].X;
            var dz = (long)_positions[participant.Index].Z - _positions[target].Z;
            if (dx * dx + dz * dz < best)
                (credited, best) = (participant.Index, dx * dx + dz * dz);
        }
        if (credited < 0 || Find(credited) is not { } player)
            return false;
        BroadcastLastAttacker(target, struck.Spawn.ObjectId, player.Spawn.ObjectId, outbound);
        AuthorityLine($"NPC credit: p{target} fell to NPC role {attackerRole} (team {team}); event 16 names p{credited}'s object " +
            $"{player.Spawn.ObjectId}, the nearest player of that team.");
        PlayerDown(target, credited, outbound);
        return true;
    }
}
