using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static WitherLockTestingRule _witherLockRule = WitherLockTestingRule.Others;

    /// <summary>The rule of every match started afterwards (testing.witherLock, set once at start).</summary>
    public static void UseWitherLockRule(WitherLockTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.witherLock must be others or everyone.");
        _witherLockRule = rule;
    }

    public static WitherLockTestingRule WitherLockRule => _witherLockRule;

    private readonly WitherLockTestingRule _witherLock = _witherLockRule;

    /// <summary>The lock's trace lines a match writes at most (queued, written after the match lock).</summary>
    public const int WitherTraceLines = 40;

    private int _witherTrace;
    private int _witherUserSeen = -1;
    private DateTimeOffset _witherUntilSeen;
    private readonly DateTimeOffset[] _witherChargeSeen = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    /// <summary>The start line of testing.witherLock.</summary>
    public static string WitherLockStartLine(WitherLockTestingRule rule, AdvanceEffectsTestingRule advanceEffects) =>
        $"Wither lock: {rule} (" + (rule == WitherLockTestingRule.Everyone
            ? "while a player's Wither (advance 31) is in force no gauge rises, the user's own too: no charge stance, hits, hits taken, " +
              "Remedy, red Life or Fury; a charge held through the lock counts again from it; items 19, 28 and 29 still fill the " +
              "gauge and a full gauge may still be used"
            : "while a player's Wither (advance 31) is in force every other player's gauge gets no charge, hits, hits taken, Remedy, " +
              "red Life or Fury; the user's own gauge still fills") +
        (advanceEffects == AdvanceEffectsTestingRule.Table ? "" : "; no effect: advanceEffects is off, no Wither locks a gauge") + ").";

    /// <summary>The first living participant with a Wither in force, whoever asks (no self exception); −1 for none.</summary>
    private int WitherUser()
    {
        foreach (var other in Participants)
            if (!_down[other.Index] && AdvanceInForce(other.Index) == WitherAdvance)
                return other.Index;
        return -1;
    }

    /// <summary>True while any living participant's Wither is in force; a new lock writes one line.</summary>
    private bool AnyWither()
    {
        var user = WitherUser();
        if (user < 0)
            return false;
        if (user != _witherUserSeen || _advanceUntil[user] != _witherUntilSeen)
        {
            (_witherUserSeen, _witherUntilSeen) = (user, _advanceUntil[user]);
            if (_witherTrace++ < WitherTraceLines)
                AuthorityLine($"Musou locked by Wither (p{user}, {Math.Max(0, (_witherUntilSeen - _clock()).TotalSeconds):0.#} s left): no gauge " +
                    $"rises, p{user}'s own too (charge, hits, hits taken, Remedy, red Life, Fury); items still fill it and a full gauge " +
                    "may still be used.");
        }
        return true;
    }

    /// <summary>
    /// Everyone: the charge stance of a locked participant counts again from now (<see cref="BattleMusouGauge.HoldCharge"/>); true when it
    /// is locked.
    /// </summary>
    private bool HeldByWither(int participant, BattleMusouGauge gauge, DateTimeOffset now)
    {
        if (!WitherLocks(participant))
            return false;
        if (!gauge.Charging)
            return true;
        gauge.HoldCharge(now);
        if (_witherChargeSeen[participant] == _witherUntilSeen)
            return true;
        _witherChargeSeen[participant] = _witherUntilSeen;
        if (_witherTrace++ < WitherTraceLines)
            AuthorityLine($"Musou locked by Wither (p{_witherUserSeen}): p{participant} charge refused at {gauge.Value}/{gauge.Maximum}; " +
                "the charge counts again from now.");
        return true;
    }
}
