using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static WithdrawTimingTestingRule _withdrawTimingRule = WithdrawTimingTestingRule.Revive;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseWithdrawTimingRule(WithdrawTimingTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.withdrawTiming must be revive or corpse.");
        _withdrawTimingRule = rule;
    }

    public static WithdrawTimingTestingRule WithdrawTimingRule => _withdrawTimingRule;

    private readonly WithdrawTimingTestingRule _withdrawTiming = _withdrawTimingRule;

    /// <summary>Per place: the revive time of the fall whose event 19 went at its corpse report.</summary>
    private readonly DateTimeOffset[] _withdrawnFor = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    /// <summary>Per client × place (<see cref="View"/>): the seat that was sent the place's event 19 at that report.</summary>
    private readonly Seat?[] _withdrawnSeat = new Seat?[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];

    private bool WithdrawAtCorpse => _withdrawTiming == WithdrawTimingTestingRule.Corpse;

    /// <summary>The start line of the rule.</summary>
    public static string WithdrawTimingStartLine(WithdrawTimingTestingRule rule) =>
        $"Withdraw timing: {rule} (" + (rule == WithdrawTimingTestingRule.Corpse
            ? "event 19 to the other clients when the fallen player's own client reports its corpse gone (C2S 17 with role 0), a fill-in's " +
              "when the client it is handed to reports its role; events 28 and 32 stay with the return, a client not sent event 19 at the " +
              "report gets it with the return, and under luck random that event 19 ends the client's copy of the advance timer (a class-21 " +
              "holder's inside the match lock)"
            : "event 19 to the other clients with the return, the revive wait after the fall") + ").";

    /// <summary>A C2S 17 under corpse: role 0 from a fallen player is the end of its own corpse.</summary>
    private void CorpseReported(int reporter, ushort role, Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        int place;
        if (role == 0 && _down[reporter])
            place = reporter;
        else if (role > 0 && role < ArenaBattleCodec.RoleCount && _fillIns is { } state &&
                 _fillInDown[ParticipantOfId(reporter, role)] && state.Driver[ParticipantOfId(reporter, role)] == reporter)
            place = ParticipantOfId(reporter, role);
        else
            return;
        if (_withdrawnFor[place] == _reviveAt[place])
            return;
        _withdrawnFor[place] = _reviveAt[place];
        Dictionary<long, List<byte[]>>? ordered = null;
        if (LuckRandom && Find(place) is { } player && IsClassTwentyOneHolder(player))
            ordered = new Dictionary<long, List<byte[]>>(Views);
        foreach (var other in SeatsExcept(place))
        {
            _withdrawnSeat[View(other.Participant, place)] = other;
            if (ordered is not null)
                Queue(ordered, other.Participant, ArenaBattleCodec.Withdraw(new ArenaBattleCodec.Events(), place));
            else
            if (PlayerMapShared && WithdrawFillInAtOwnersCorpse(RelayTo(relays, other.Participant), other.Participant, place, now)) { } else
                ArenaBattleCodec.Withdraw(RelayTo(relays, other.Participant), place);
            if (LuckRandom) _seenAdvanceUntil[View(other.Participant, place)] = default;
        }
        if (ordered is not null)
            FlushOrdered(ordered, ledger: true);
        if (ReviveRuleAdded) AuthorityLine(CorpseWithdrawLine(place, reporter, role, now)); else
        AuthorityLine($"withdraw timing: p{place}'s corpse is gone on p{reporter}'s client (C2S 17, role {role}) " +
            $"{(now - (_reviveAt[place] - ReviveWait)).TotalMilliseconds:0} ms after the fall; {CorpseEvents(place)}, " +
            $"the return in {(_reviveAt[place] - now).TotalMilliseconds:0} ms.");
    }

    /// <summary>At the return: the seat was sent this fall's event 19 at its corpse report, so it gets event 32 alone.</summary>
    private bool WithdrawnAtCorpse(int place, Seat seat) =>
        WithdrawAtCorpse && _withdrawnFor[place] == _reviveAt[place] && ReferenceEquals(_withdrawnSeat[View(seat.Participant, place)], seat);
}
