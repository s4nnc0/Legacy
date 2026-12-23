using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="FriendlyBombsTestingRule"/>: the bomb of Iron Rod's Jump Charge on a teammate.</summary>
public sealed partial class ArenaMatch
{
    private static FriendlyBombsTestingRule _friendlyBombsRule = FriendlyBombsTestingRule.Off;

    /// <summary>
    /// The rule of every match created afterwards (testing.friendlyBombs, set once at start); a value outside the enum is refused.
    /// </summary>
    public static void UseFriendlyBombsRule(FriendlyBombsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.friendlyBombs must be off or jumpCharge.");
        _friendlyBombsRule = rule;
    }

    public static FriendlyBombsTestingRule FriendlyBombsRule => _friendlyBombsRule;

    private readonly FriendlyBombsTestingRule _friendlyBombs = _friendlyBombsRule;

    /// <summary>This match's rule is not <see cref="FriendlyBombsTestingRule.Off"/>.</summary>
    private bool FriendlyBombsOn => _friendlyBombs != FriendlyBombsTestingRule.Off;

    /// <summary>
    /// Attack record 214: the bomb of Iron Rod's Jump Charge (motion 199 -> 213 -> 214), the only parent of 214 being 213.
    /// </summary>
    public const ushort JumpChargeBomb = 214;

    /// <summary>The friendly bomb lines a match writes at most; every bomb is still counted.</summary>
    public const int FriendlyBombTraceLines = 100;

    private int _friendlyBombTrace;
    private int _friendlyBombHits;
    private int _friendlyBombLife;

    /// <summary>The start line of the rule: none under off.</summary>
    public static string? FriendlyBombsStartLine(FriendlyBombsTestingRule rule) =>
        rule == FriendlyBombsTestingRule.Off ? null
            : $"Friendly bombs: {rule} (attack {JumpChargeBomb}, the bomb of Iron Rod's Jump Charge, that the struck teammate's own client " +
              "reports takes the damage of the same hit on an enemy, never below 1 Life: event 37 only, no fall, K.O., point or Musou; the " +
              "thrower's own report, the thrower itself and every other attack between teammates are refused unchanged).";

    /// <summary>Under jumpCharge, before the refusals of a hit between two players.</summary>
    private bool FriendlyBomb(int reporter, WorldHit combat, int attacker, int target, bool victimSide, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (_reportedHit is not { AttackId: JumpChargeBomb } || !victimSide || attacker == target ||
            Find(attacker) is not { } striker || Find(target) is not { } struck || striker.Team != struck.Team)
            return false;
        var refusal = _down[attacker] || _down[target] || _health[target] == 0 ? "a fallen player"
            : now < _protectedUntil[target] ? "just revived" : "";
        if (refusal.Length != 0)
        {
            if (HitTraced) Trace($"hit event {combat.EventId} from p{reporter} (roles {combat.AttackerId} -> {combat.TargetId}: p{attacker} -> " +
                $"p{target}) ignored: friendly bomb, {refusal}");
            return true;
        }
        var damage = DamageToPlayer(attacker, target);
        var taken = (ushort)Math.Min(damage, Math.Max(0, _health[target] - 1));
        if (taken > 0)
            DamagePlayer(target, taken, outbound);
        _friendlyBombHits++;
        _friendlyBombLife += taken;
        if (_friendlyBombTrace++ < FriendlyBombTraceLines)
            ConsoleLog.Info($"Arena match {Id}: friendly bomb p{attacker} -> p{target} (attack {JumpChargeBomb}, reported by the target): " +
                $"damage {damage}, Life {_health[target]}/{_maximum[target]}{(taken < damage ? " (a bomb leaves 1 Life)" : "")}.");
        return true;
    }
}
