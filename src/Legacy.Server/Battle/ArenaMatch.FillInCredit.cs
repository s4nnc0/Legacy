using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static FillInCreditTestingRule _fillInCreditRule = FillInCreditTestingRule.Commander;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseFillInCreditRule(FillInCreditTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.fillInCredit must be commander or client.");
        _fillInCreditRule = rule;
    }

    public static FillInCreditTestingRule FillInCreditRule => _fillInCreditRule;

    private readonly FillInCreditTestingRule _fillInCredit = _fillInCreditRule;

    private bool FillInCreditByClient => _fillInCredit == FillInCreditTestingRule.Client;

    /// <summary>The start line of the rule; with fillInCombat off it has no effect.</summary>
    public static string FillInCreditStartLine(FillInCreditTestingRule rule, FillInCombatTestingRule combat) =>
        $"Fill-in credit: {rule} (" + (rule == FillInCreditTestingRule.Client
            ? "as the client does: a player who fells a fill-in gets the K.O. (event 4), and the commander K.O. and team point " +
              "only when no participant of the fill-in's team is human (each one left as a COM); a fill-in that fells a player scores nothing"
            : "a player who fells a fill-in scores a commander K.O. and a team point, a fill-in that fells a player a team point") +
        (combat == FillInCombatTestingRule.On ? "" : "; no effect: fillInCombat is off") + ").";

    /// <summary>A player felled a fill-in under client: the fall, event 16 and the return; the commander K.O.</summary>
    private void FillInFallByClient(int place, int attacker, Dictionary<long, List<byte[]>> outbound)
    {
        if (!FillInTeamHasHuman(place % 2))
        {
            AuthorityLine($"fill-in credit: no participant of team {place % 2} is human (each a COM); p{attacker}'s K.O. of fill-in p{place} is a commander's.");
            PlayerDown(place, attacker, outbound);
            return;
        }
        PlayerDown(place, null, outbound);
        if (Find(attacker) is not { } striker)
            return;
        _knockouts[attacker]++;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Knockouts(new ArenaBattleCodec.Events(),
                striker.Spawn.ObjectId, (ushort)Math.Min(_knockouts[attacker], (1 << 14) - 1)));
        AuthorityLine($"fill-in credit: K.O. by p{attacker} on fill-in p{place}, no commander K.O. (team {place % 2} holds a human);  " +
            $"team 0 {_teamScore[0]} - team 1 {_teamScore[1]}.");
        AnnounceKnockouts(attacker, outbound);
    }

    /// <summary>A fill-in felled a player under client: the withdrawal alone, no team point.</summary>
    private void FillInKnockoutByClient(int place, int target) =>
        AuthorityLine($"fill-in credit: fill-in p{place} felled p{target}, no team point (a fill-in is neither human nor COM); " +
            $"team 0 {_teamScore[0]} - team 1 {_teamScore[1]}.");

    private bool FillInTeamHasHuman(int team)
    {
        foreach (var participant in Participants)
            if (participant.Team == team && !_stand[participant.Index])
                return true;
        return false;
    }

    /// <summary>The withdrawals of a place (Results +52).</summary>
    internal int WithdrawalsOf(int participant) { lock (_gate) return _withdrawals[participant]; }
}
