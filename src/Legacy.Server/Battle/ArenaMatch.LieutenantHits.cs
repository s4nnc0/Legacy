using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    public const ushort LieutenantServerLife = 1200;
    public static readonly TimeSpan LieutenantReturn = TimeSpan.FromSeconds(15);

    private readonly ushort[] _ltLife = Enumerable.Repeat(LieutenantServerLife, ArenaBattleCodec.RoleCount).ToArray();
    private readonly bool[] _ltDown = new bool[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _ltDownAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private int _ltHitLines;

    private bool LieutenantsFight => _lieutenants == LieutenantTestingRule.Fight;

    /// <summary>The master of a lieutenant's role that stands on the field, or −1.</summary>
    private int MasterOfRole(ushort role)
    {
        var master = MasterOfId(role);
        return master is >= 0 and < ArenaBattleCodec.RoleCount && _ltPresent[master] && !_ltDown[master] ? master : -1;
    }

    private int TeamOfMaster(int master) => Find(master)?.Team ?? -1;

    private ushort ShownLieutenantLife(int master) => OfficerLifeBars.Shown(_ltLife[master], LieutenantServerLife, LieutenantMaximum(master));

    /// <summary>A hit with a lieutenant on either side, when lieutenants fight; false leaves the hit to the other paths.</summary>
    private bool LieutenantHit(int reporter, WorldHit combat, ArenaBattleCodec.Events own, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (!LieutenantsFight)
            return false;
        var attackerMaster = MasterOfRole(combat.AttackerId);
        var targetMaster = MasterOfRole(combat.TargetId);
        if (attackerMaster < 0 && targetMaster < 0)
            return false;
        // A lieutenant's skill that takes no Life changes nothing on an NPC or a lieutenant (ArenaMatch.LieutenantSkills.cs).
        if (attackerMaster >= 0 && (targetMaster >= 0 || ArenaNpcField.IsNpcRole(combat.TargetId)) && HarmlessSkillHit())
            return true;
        if (targetMaster >= 0)
            HitOnLieutenant(reporter, combat, attackerMaster, targetMaster, own, now, outbound);
        else if (ArenaNpcField.IsNpcRole(combat.TargetId))
            LieutenantHitsNpc(reporter, combat, attackerMaster, now, outbound);
        else if (combat.TargetId < ArenaBattleCodec.RoleCount && !LieutenantSkillOnPlayer(reporter, combat, attackerMaster, now, outbound))
            LieutenantHitsPlayer(reporter, combat, attackerMaster, now, outbound);
        return true;
    }

    private void LieutenantHitsNpc(int reporter, WorldHit combat, int master, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        var role = combat.TargetId;
        var team = _npcs.TeamOf(role);
        var decider = DeciderOf(role, reporter) is >= 0 and var owner ? owner : master;
        if (reporter != decider || team < 0 || team == TeamOfMaster(master) || _npcs.HealthOf(role) == 0)
            return;
        NoteEngagement(role, master, now);
        if (!_npcs.TryDamage(role, NpcOnNpcDamage, now, TeamOfMaster(master), out var remaining, out var fell, out var capture,
                out var fallen, out var meter))
            return;
        if (meter is { } moved)
            BroadcastMeter(moved, outbound);
        LieutenantKillDrop(fallen, role, now, outbound);
        if (BurnPathsOn) BurnFromLieutenantHit(reporter, master, role, fell, now, outbound);
        BroadcastNpc(role, remaining, fell, outbound);
        if (capture is not null && _ltRow[master] is { } row)
            BroadcastCapture(capture, row.ObjectId, $"p{master}'s lieutenant (object {row.ObjectId})", outbound);
        LieutenantLine($"p{master}'s lieutenant hit NPC role {role}: Life {remaining}{(fell ? ", defeated" : "")}");
        NotePhase(PhaseLieutenantOnNpc, now);
    }

    private void LieutenantHitsPlayer(int reporter, WorldHit combat, int master, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        var target = ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        if (target != reporter || Find(target) is not { } struck || struck.Team == TeamOfMaster(master) || _down[target] ||
            _health[target] == 0 || now < _protectedUntil[target])
            return;
        var lifeBefore = _health[target];
        if (_npcStats == NpcStatsTestingRule.Retail) PrepareLieutenantStatsHit(target, master);
        var fell = DamagePlayer(target, Scaled(-1, target, NpcHitOn(target)), outbound);
        if (WindSlowOwnBase) SlowForLieutenantWind(master, target, fell, now, outbound);
        if (!fell)
        {
            // As an NPC's hit: the struck player's gauge takes its share (NpcHitsPlayer).
            var gained = new ArenaBattleCodec.Events();
            GainMusouTaken(target, -1, lifeBefore - _health[target], gained);
            if (gained.Count > 0)
                Queue(outbound, target, gained);
        }
        LieutenantLine($"p{master}'s lieutenant hit p{target}: Life {_health[target]}/{_maximum[target]}{(fell ? ", defeated" : "")}");
        if (!fell)
            return;
        if (CreditLieutenantFall(target, struck, master, outbound)) return;
        BroadcastLastAttacker(target, struck.Spawn.ObjectId, _ltRow[master]?.ObjectId ?? ArenaBattleCodec.NoAttacker, outbound);
        PlayerDown(target, null, outbound);
    }

    private void HitOnLieutenant(int reporter, WorldHit combat, int attackerMaster, int master, ArenaBattleCodec.Events own,
        DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (reporter != _npcOwner[LieutenantIdOf(master)])
            return;
        int attackerTeam;
        ushort damage;
        var player = -1;
        if (attackerMaster >= 0)
        {
            attackerTeam = TeamOfMaster(attackerMaster);
            damage = NpcOnNpcDamage;
        }
        else if (ArenaNpcField.IsNpcRole(combat.AttackerId))
        {
            attackerTeam = _npcs.TeamOf(combat.AttackerId);
            damage = NpcOnNpcDamage;
        }
        else
        {
            player = ArenaBattleCodec.ParticipantOf(reporter, combat.AttackerWire);
            if (Find(player) is not { } striker || _down[player])
                return;
            attackerTeam = striker.Team;
            damage = DamageToNpc(player, LieutenantIdOf(master));
        }
        if (attackerTeam < 0 || attackerTeam == TeamOfMaster(master))
            return;
        _ltLife[master] = (ushort)Math.Max(0, _ltLife[master] - damage);
        var role = LieutenantRoleOf(master);
        var id = LieutenantIdOf(master);
        var fell = _ltLife[master] == 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            if (!SeenBy(seat.Participant, master))
                continue;
            var events = ArenaBattleCodec.Health(new ArenaBattleCodec.Events(), role, ShownLieutenantLife(master));
            if (fell) ArenaBattleCodec.Defeat(events, role);
            Queue(outbound, seat.Participant, events);
        }
        if (player >= 0)
        {
            // As a hit on an NPC: the striker's gauge rises, and a vorpal hit drains it (PlayerHitsNpc).
            GainMusou(player, reporter, own, outbound);
            DrainForVorpal(player, -1, fell, outbound);
        }
        LieutenantLine($"p{master}'s lieutenant hit by {(player >= 0 ? $"p{player}" : $"role {combat.AttackerId}")}: Life " +
            $"{_ltLife[master]}/{LieutenantServerLife} (shown {ShownLieutenantLife(master)}/{LieutenantMaximum(master)}){(fell ? ", defeated" : "")}");
        if (!fell)
            return;
        _ltDown[master] = true;
        _ltDownAt[master] = now;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
            _handoverRetries.Remove((viewer, id));
        _transferTo[id] = NoOwner;
        if (player < 0 || Find(player) is null)
            return;
        _knockouts[player]++;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Knockouts(new ArenaBattleCodec.Events(),
                Find(player)!.Spawn.ObjectId, (ushort)Math.Min(_knockouts[player], (1 << 14) - 1)));
        AnnounceKnockouts(player, outbound);
        if (_ltFlasks is not null) LieutenantFelledBy(player, master, now, outbound);
    }

    /// <summary>Every tick: a fallen lieutenant whose master stands comes back beside it 15 s after its fall.</summary>
    private void LieutenantTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!LieutenantsFight)
            return;
        for (var master = 0; master < ArenaBattleCodec.RoleCount; master++)
        {
            if (!_ltDown[master] || !_ltPresent[master] || _ltRow[master] is not { } row || now - _ltDownAt[master] < LieutenantReturn ||
                _seats[master] is not { Populated: true, Connected: true } || _down[master] || _gone[master])
                continue;
            var role = LieutenantRoleOf(master);
            var id = LieutenantIdOf(master);
            var place = row with
            {
                X = (ushort)Math.Clamp(_positions[master].X, 0, LieutenantPlaceLimit),
                Z = (ushort)Math.Clamp(_positions[master].Z, 0, LieutenantPlaceLimit),
            };
            var group = new CampaignNpcGroup(place, role, [], LieutenantMaximum(master), 0);
            _ltDown[master] = false;
            _ltLife[master] = LieutenantServerLife;
            _npcOwner[id] = master;
            _ownerSince[id] = now;
            _npcPlaced[id] = false;
            if (PlayerMapShared) NoteMapLieutenant(master, place);
            if (PlayerMapShared) ForgetMapLieutenant(master);
            foreach (var seat in PopulatedSeats(-1))
            {
                var packets = new List<byte[]>
                {
                    CampaignBattleCodec.BuildRetire(seat.Sequence, role),
                    ArenaBattleCodec.Rearm(new ArenaBattleCodec.Events(), row.ObjectId).Build(seat.Sequence),
                    CampaignBattleCodec.BuildNpcGroup(seat.Sequence, group),
                };
                if (seat.Participant != master)
                    packets.Add(ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)master, role).Build(seat.Sequence));
                packets.Add(ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(seat.Sequence));
                Queue(outbound, seat.Participant, packets);
                Seen(seat.Participant, master, true);
            }
            LieutenantLog($"Arena match {Id}: p{master}'s lieutenant comes back beside it at {place.X}/{place.Z} " +
                $"({(now - _ltDownAt[master]).TotalSeconds:0.0} s after its fall).");
        }
    }

    /// <summary>A late seat: a lieutenant that is down is not sent; a hurt one gets its Life after its event 29 and 30.</summary>
    private bool LieutenantShownTo(int master) => !_ltDown[master];

    private byte[]? LateLieutenantLife(int master, int sequence) =>
        LieutenantsFight && _ltLife[master] < LieutenantServerLife
            ? ArenaBattleCodec.Health(new ArenaBattleCodec.Events(), LieutenantRoleOf(master), ShownLieutenantLife(master)).Build(sequence)
            : null;

    private void LieutenantLine(string line)
    {
        if (LieutenantLineSplit(line)) return;
        if (_ltHitLines++ < 150)
            ConsoleLog.Info($"Arena match {Id}: {line}.");
    }

    internal ushort LieutenantLifeOf(int master) { lock (_gate) return _ltLife[master]; }

    internal bool LieutenantDown(int master) { lock (_gate) return _ltDown[master]; }
}
