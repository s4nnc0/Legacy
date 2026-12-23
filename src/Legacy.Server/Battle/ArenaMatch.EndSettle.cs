using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static EndSettleTestingRule _endSettleRule = EndSettleTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseEndSettleRule(EndSettleTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.endSettle must be off or withdrawals.");
        _endSettleRule = rule;
    }

    public static EndSettleTestingRule EndSettleRule => _endSettleRule;

    private readonly EndSettleTestingRule _endSettle = _endSettleRule;

    private bool EndSettleOn => _endSettle == EndSettleTestingRule.Withdrawals;

    /// <summary>
    /// From the time limit or the tenth commander K.O. on (withdrawals only): no fall of a player or a fill-in credits anyone.
    /// </summary>
    private bool _creditFrozen;

    /// <summary>The tick in which the time limit was reached (withdrawals only).</summary>
    private DateTimeOffset? _settleSince;

    /// <summary>Per place: down at the time limit, so its return is awaited, and the revive time it had then.</summary>
    private readonly bool[] _settleWaits = new bool[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _settleReviveAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    /// <summary>The team of the tenth commander K.O. whose victim's return is awaited (-1: none), the victim and its revive time.</summary>
    private int _tenthTeam = -1;
    private int _tenthVictim = -1;
    private DateTimeOffset _tenthReviveAt;

    private bool _settleLeaveTold;

    /// <summary>The start line of the rule.</summary>
    public static string EndSettleStartLine(EndSettleTestingRule rule) =>
        $"End settle: {rule} (" + (rule == EndSettleTestingRule.Withdrawals
            ? "at the time limit 64:02 waits for the returns of the players and fill-ins down at that moment (at most the revive wait " +
              "and one tick), at the tenth commander K.O. for its victim's return, and goes in that tick after events 28, 19 and 32, so " +
              "every client counts those K.O.s; from then on no fall of a player or a fill-in credits anyone (an NPC's or a lieutenant's " +
              "is still a K.O.) and its event 16 names no attacker, and a player who leaves ends nothing; under a Melee objective the " +
              "limit ends at once"
            : "64:02 at the time limit and at the tenth commander K.O. at once; a withdrawal still scheduled then reaches no client") +
        ").";

    private string FrozenSince => _tenthTeam >= 0 ? $"team {_tenthTeam}'s tenth commander K.O." : "the time limit";

    /// <summary>A fall while credit is frozen: no killer (one line when the fall had one).</summary>
    private int? FrozenFall(int target, int? attacker)
    {
        if (attacker is { } killer)
            AuthorityLine($"end settle: p{target}'s fall to p{killer} credits nobody (credit frozen since {FrozenSince}).");
        return null;
    }

    /// <summary>Event 16's killer while credit is frozen.</summary>
    private ushort FrozenAttacker(ushort attackerObject)
    {
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
        {
            var named = Find(place)?.Spawn.ObjectId ?? (place < Objects.Count ? Objects[place].ObjectId : (ushort?)null);
            if (named == attackerObject)
                return ArenaBattleCodec.NoAttacker;
        }
        return attackerObject;
    }

    /// <summary>A fill-in felled a player while credit is frozen: no team point (one line).</summary>
    private void FrozenFillInPoint(int place, int target) =>
        AuthorityLine($"end settle: fill-in p{place}'s fall of p{target} scores no point (credit frozen since {FrozenSince}).");

    /// <summary>
    /// After a commander K.O. raised a team's score: the tenth does not end the battle at once; credit freezes and 64:02 waits for the
    /// victim's return (<see cref="SettleDue"/>).
    /// </summary>
    private void SettleTenth(int team, int victim)
    {
        if (_teamScore[team] < KnockoutsToWin || ObjectiveKeepsPlaying(TenCommandersReason) || _tenthTeam >= 0)
            return;
        _tenthTeam = team;
        _tenthVictim = victim;
        _tenthReviveAt = _reviveAt[victim];
        _creditFrozen = true;
        AuthorityLine($"end settle: team {team}'s tenth commander K.O. (p{victim}); credit frozen, 64:02 waits for p{victim}'s " +
            $"return in {Math.Max(0, (_tenthReviveAt - _clock()).TotalMilliseconds):0} ms.");
    }

    /// <summary>
    /// The time limit, every tick from its first: the first time, credit freezes and the places down now are the ones whose returns 64:02
    /// waits for.
    /// </summary>
    private void SettleAtLimit(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_settleSince is not null || _startedAt is not { } started || now - started < TimeSpan.FromSeconds(Rules.TimeLimitSeconds))
            return;
        if (HasMeleeObjective)
        {
            AuthorityLine("end settle: time limit under a Melee objective; 64:02 now.");
            Finish(TimeLimitOutcome(), outbound, "time limit");
            return;
        }
        _settleSince = now;
        _creditFrozen = true;
        if (_tenthTeam >= 0)
        {
            AuthorityLine($"end settle: time limit while 64:02 waits for p{_tenthVictim}'s return; team {_tenthTeam}'s tenth commander K.O. decides.");
            return;
        }
        var waiting = new List<string>();
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
        {
            if (!_down[place])
                continue;
            _settleWaits[place] = true;
            _settleReviveAt[place] = _reviveAt[place];
            waiting.Add($"p{place} in {Math.Max(0, (_reviveAt[place] - now).TotalMilliseconds):0} ms");
        }
        if (waiting.Count == 0)
        {
            AuthorityLine("end settle: time limit with nobody down; 64:02 now.");
            Finish(TimeLimitOutcome(), outbound, "time limit");
            return;
        }
        AuthorityLine($"end settle: time limit; credit frozen, 64:02 waits for the returns of {string.Join(", ", waiting)} (at most " +
            $"{(ReviveWait + TickInterval).TotalMilliseconds:0} ms).");
    }

    /// <summary>
    /// The end of every tick, after the players' and the fill-ins' returns: a tenth commander K.O. ends the battle once its victim's return
    /// went out.
    /// </summary>
    private void SettleDue(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (Outcome is not null || _startedAt is null)
            return;
        if (_tenthTeam >= 0)
        {
            if (_down[_tenthVictim] && _reviveAt[_tenthVictim] == _tenthReviveAt)
                return;
            AuthorityLine($"end settle: p{_tenthVictim}'s return went out; team {_tenthTeam}'s tenth commander K.O. ends the battle.");
            Finish(_tenthTeam == 0 ? ArenaOutcomeCode.FirstTeamWins : ArenaOutcomeCode.SecondTeamWins, outbound, TenCommandersReason);
            return;
        }
        if (_settleSince is not { } since)
            return;
        var left = new List<int>();
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
        {
            if (!_settleWaits[place])
                continue;
            if (_down[place] && _reviveAt[place] == _settleReviveAt[place])
                left.Add(place);
            else
                _settleWaits[place] = false;
        }
        if (left.Count > 0 && now < since + ReviveWait + TickInterval)
            return;
        AuthorityLine(left.Count == 0
            ? $"end settle: every awaited return went out {(now - since).TotalMilliseconds:0} ms after the time limit; 64:02 follows."
            : $"end settle: the wait's bound ({(ReviveWait + TickInterval).TotalMilliseconds:0} ms after the time limit) passed with " +
              $"{string.Join(", ", left.Select(place => $"p{place}"))} still down; 64:02 now.");
        Finish(TimeLimitOutcome(), outbound, "time limit");
    }

    /// <summary>
    /// A leave while 64:02 waits (the time limit's or a tenth commander K.O.'s): no forfeit and no end without records, the wait's own end
    /// decides (true, one line).
    /// </summary>
    private bool SettleHoldsLeave()
    {
        if (Outcome is not null || _tenthTeam < 0 && _settleSince is null)
            return false;
        if (!_settleLeaveTold)
        {
            _settleLeaveTold = true;
            AuthorityLine("end settle: a player left while 64:02 waits; no forfeit, the wait's end decides.");
        }
        return true;
    }
}
