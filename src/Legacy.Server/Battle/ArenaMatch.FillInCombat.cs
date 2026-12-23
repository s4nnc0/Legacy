using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static FillInCombatTestingRule _fillInCombatRule = FillInCombatTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseFillInCombatRule(FillInCombatTestingRule rule) => _fillInCombatRule = rule;

    public static FillInCombatTestingRule FillInCombatRule => _fillInCombatRule;

    private readonly FillInCombatTestingRule _fillInCombat = _fillInCombatRule;

    private readonly bool[] _fillInDown = new bool[ArenaBattleCodec.RoleCount];
    private int _fillInCombatTrace;

    /// <summary>The fill-ins start with their full Life at their authored places.</summary>
    private void ArmFillInCombat(FillInState state)
    {
        if (_fillInCombat != FillInCombatTestingRule.On)
            return;
        foreach (var place in state.Seats)
        {
            _health[place] = _maximum[place] = state.Life;
            _positions[place] = (Objects[place].X, Objects[place].Z);
        }
    }

    public bool IsFillInDown(int place) { lock (_gate) return _fillInDown[place]; }

    /// <summary>A hit with a fill-in on one side (already counted by NoteFillInHit): applied under On.</summary>
    private void FillInCombatHit(int reporter, WorldHit combat, bool attackerNpc, bool targetNpc, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (_fillInCombat != FillInCombatTestingRule.On || _fillIns is not { } state || Outcome is not null || attackerNpc || targetNpc)
            return;
        var attacker = ArenaBattleCodec.ParticipantOf(reporter, combat.AttackerWire);
        var target = ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        if (attacker < 0 || target < 0 || attacker % 2 == target % 2)
            return;
        if (state.IsSeat[target] && !state.IsSeat[attacker])
            PlayerHitsFillIn(state, reporter, attacker, target, now, outbound);
        else if (state.IsSeat[attacker] && !state.IsSeat[target])
            FillInHitsPlayer(attacker, target, reporter, now, outbound);
    }

    private void PlayerHitsFillIn(FillInState state, int reporter, int attacker, int place, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        // The fill-in's owner decides its hits; with no owner, the attacker's own client does.
        var decider = state.Driver[place] >= 0 ? state.Driver[place] : attacker;
        if (reporter != decider || Find(attacker) is not { } striker || _down[attacker] || _fillInDown[place] ||
            _health[place] == 0 || now < _protectedUntil[place])
            return;
        if (FillInHitByFormula) ArmFillInHitOnFillIn(attacker, place);
        var fell = DamagePlayer(place, (ushort)Math.Max(1, _maximum[place] / 10), outbound);
        if (_fillInCombatTrace++ < 60 || fell)
            ConsoleLog.Info($"Arena match {Id}: p{attacker} hit fill-in p{place} (reported by p{reporter}): Life {_health[place]}/" +
                $"{_maximum[place]}{(fell ? ", defeated" : "")}.");
        if (!fell)
            return;
        _fillInDown[place] = true;
        BroadcastLastAttacker(place, Objects[place].ObjectId, striker.Spawn.ObjectId, outbound);
        if (EndSettleOn && _creditFrozen) PlayerDown(place, attacker, outbound); else
        if (FillInCreditByClient) FillInFallByClient(place, attacker, outbound); else
        PlayerDown(place, attacker, outbound);
    }

    private void FillInHitsPlayer(int place, int target, int reporter, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        // A hit on a player counts from that player's own client, as between players.
        if (reporter != target || Find(target) is not { } struck || _fillInDown[place] || _down[target] || _health[target] == 0 ||
            now < _protectedUntil[target])
            return;
        if (FillInHitByFormula) ArmFillInHitOnPlayer(place, target);
        var fell = DamagePlayer(target, (ushort)Math.Max(1, _maximum[target] / 10), outbound);
        if (NpcHitTraceOn) TraceFillInHit(target, fell);
        if (WindSlowOwnBase) SlowForFillInWind(place, target, fell, now, outbound);
        if (_fillInCombatTrace++ < 60 || fell)
            ConsoleLog.Info($"Arena match {Id}: fill-in p{place} hit p{target}: Life {_health[target]}/{_maximum[target]}" +
                $"{(fell ? ", defeated" : "")}.");
        if (!fell)
            return;
        BroadcastLastAttacker(target, struck.Spawn.ObjectId, Objects[place].ObjectId, outbound);
        PlayerDown(target, null, outbound);
        if (FillInCreditByClient) { FillInKnockoutByClient(place, target); return; }
        if (EndSettleOn && _creditFrozen) { FrozenFillInPoint(place, target); return; }
        // The client counts a fall to a COM as a commander's; the server keeps the team score with it.
        var team = place % 2;
        _teamScore[team]++;
        ConsoleLog.Info($"Arena match {Id}: commander K.O. by fill-in p{place} on p{target}; team 0 {_teamScore[0]} - team 1 {_teamScore[1]}.");
        if (EndSettleOn) SettleTenth(team, target); else
        if (_teamScore[team] >= KnockoutsToWin)
            Finish(team == 0 ? ArenaOutcomeCode.FirstTeamWins : ArenaOutcomeCode.SecondTeamWins, outbound, "ten commander K.O.s");
    }

    /// <summary>A fallen fill-in comes back after the revive wait, in its side's nearest base or at its start, owned again.</summary>
    private void FillInCombatTick(FillInState state, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_fillInCombat != FillInCombatTestingRule.On)
            return;
        foreach (var place in state.Seats)
        {
            if (!_fillInDown[place] || now < _reviveAt[place])
                continue;
            _fillInDown[place] = false;
            if (ReviveRuleAdded) Revived(place, now);
            _down[place] = false;
            // The withdrawal recomputes a participant's maximum (ArenaMatch.Temper.cs), which a fill-in does not have.
            _health[place] = _maximum[place] = state.Life;
            _protectedUntil[place] = now + ReviveProtection;
            var standIn = new ArenaParticipant(place, 0, 0, FillInOfficers.DefaultName(place), 0, 0, Objects[place], 0, null, 0);
            var (spot, spotName) = RevivalPlace(standIn);
            _positions[place] = (spot.X, spot.Z);
            if (PlayerMapShared) NoteMapReturn(place, spot);
            foreach (var seat in PopulatedSeats(-1))
            {
                var events = new ArenaBattleCodec.Events();
                if (WithdrawnAtCorpse(place, seat)) { } else
                if (PlayerMapShared && WithdrawFillInAtOwner(events, seat.Participant, place)) { } else
                ArenaBattleCodec.Withdraw(events, place);
                ArenaBattleCodec.Spawn(events, place, spot with { Heading = (byte)((spot.Heading + 4) & 7) }, _health[place],
                    ArenaBattleCodec.RoleOf(seat.Participant, place));
                if (PlayerMapShared) ShareMapReturn(events, seat.Participant, place, now);
                SawSpawn(seat.Participant, place);
                Queue(outbound, seat.Participant, events);
                // Its owner is told again (events 30/31/43 at the next fill-in tick).
                state.Told[seat.Participant * ArenaBattleCodec.RoleCount + place] = false;
                FillInSpawnedAtReturn(state, seat.Participant, place);
            }
            ConsoleLog.Info($"Arena match {Id}: fill-in p{place} is back at {spotName}.");
        }
    }
}
