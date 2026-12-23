using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LifeTwiceTestingRule _lifeTwiceRule = LifeTwiceTestingRule.Match;

    /// <summary>The rule of every match created afterwards (testing.lifeTwice, set once at start).</summary>
    public static void UseLifeTwiceRule(LifeTwiceTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.lifeTwice must be match or timer.");
        _lifeTwiceRule = rule;
    }

    public static LifeTwiceTestingRule LifeTwiceRule => _lifeTwiceRule;

    private readonly LifeTwiceTestingRule _lifeTwiceEnd = _lifeTwiceRule;

    /// <summary>This match ends the doubled maximum with the advance timer.</summary>
    private bool LifeTwiceTimer => _lifeTwiceEnd == LifeTwiceTestingRule.Timer;

    /// <summary>The end lines a match writes at most (queued, written after the match lock).</summary>
    public const int LifeTwiceEndLines = 40;

    private int _lifeTwiceEndLines;
    private int _lifeTwiceEnds;
    private int _lifeTwiceEndsFallen;
    private int _lifeTwiceEndSeats;

    public static string LifeTwiceStartLine(LifeTwiceTestingRule rule) => rule == LifeTwiceTestingRule.Timer
        ? "Life twice: Timer (advance type 15's doubled Life maximum ends with the advance timer or at a fall: the maximum " +
          "back to the normal one, the Life cut to it, event 23 (participant, Life) to every populated seat)."
        : "Life twice: Match (no event 23: advance type 15's doubled Life maximum lasts until the end of the match, on every client).";

    /// <summary>Every participant whose doubled maximum outlived its advance timer (run out, or cleared by the fall) ends it.</summary>
    private void LifeTwiceTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var participant in Participants)
        {
            var index = participant.Index;
            if (index is >= 0 and < ArenaBattleCodec.RoleCount && _lifeTwice[index] && now >= _advanceUntil[index])
                EndLifeTwice(index, outbound);
        }
    }

    /// <summary>The normal maximum again, the Life cut to it, event 23 of that Life to every populated seat.</summary>
    private void EndLifeTwice(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        _lifeTwice[participant] = false;
        var doubled = _maximum[participant];
        _maximum[participant] = TemperedMaximum(participant);
        if (_health[participant] > _maximum[participant])
            _health[participant] = _maximum[participant];
        var seats = 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            Queue(outbound, seat.Participant, ArenaBattleCodec.LifeTwiceEnd(new ArenaBattleCodec.Events(), participant, _health[participant]));
            seats++;
        }
        var fallen = _down[participant];
        _lifeTwiceEnds++;
        _lifeTwiceEndSeats += seats;
        if (fallen) _lifeTwiceEndsFallen++;
        if (_lifeTwiceEndLines++ < LifeTwiceEndLines)
            AuthorityLine($"p{participant} advance type {LifeTwiceAdvance} ended ({(fallen ? "fell" : "timer")}): Life maximum " +
                $"{doubled} -> {_maximum[participant]}, Life {_health[participant]} (event 23 to {seats} seat(s)).");
    }
}
