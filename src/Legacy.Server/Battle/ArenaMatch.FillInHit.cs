using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static FillInHitTestingRule _fillInHitRule = FillInHitTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseFillInHitRule(FillInHitTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.fillInHit must be off or formula.");
        _fillInHitRule = rule;
    }

    public static FillInHitTestingRule FillInHitRule => _fillInHitRule;

    public const int FillInHitTraceLines = 60;

    private const int FillInHitSetUnknown = int.MinValue;

    private readonly FillInHitTestingRule _fillInHit = _fillInHitRule;
    private int _fillInHitSet = FillInHitSetUnknown;
    private int _fillInHitOnPlayers, _fillInHitOnPlayersKept, _fillInHitOnFillIns, _fillInHitOnFillInsKept;
    private int _fillInHitLinesOnPlayers, _fillInHitLinesOnFillIns;

    /// <summary>A hit between a player and a fill-in takes the formula: the match's rule and damage formula.</summary>
    private bool FillInHitByFormula => _fillInHit == FillInHitTestingRule.Formula && _damageRule == DamageTestingRule.Formula;

    /// <summary>The world weapon W: every world actor record carries the lowest participant's (ArenaBattleCodec.BuildWorld).</summary>
    private ushort FillInWorldWeapon => Participants.Count > 0 ? Participants[0].WeaponId : (ushort)0;

    /// <summary>W's ACTT set (catalog byte 18), read once per match; −1 when the catalog gives none for W.</summary>
    private int FillInHitSet()
    {
        if (_fillInHitSet == FillInHitSetUnknown)
            _fillInHitSet = BattleMusouCatalog.ForWeapon(FillInWorldWeapon, 0)?.ActionSet ?? -1;
        return _fillInHitSet;
    }

    /// <summary>The attacker's whole Attack as a player's hit takes it (DamageToPlayer), with its own base and the base's note.</summary>
    private bool FillInHitAttackOf(int attacker, out int attack, out bool doubled, out string bases)
    {
        (attack, doubled, bases) = (0, false, "");
        if (Find(attacker) is not { } striker || !BattleWeaponStats.TryGet(striker.WeaponId, out var weapon, out _))
            return false;
        attack = weapon + TemperBonus(attacker, TemperStat.Attack) + ItemAttack(attacker) + SacrificeAllyBonus(attacker) + GearOf(attacker).Attack;
        var noDefense = 0;
        bases = WithBaseStats(attacker, -1, ref attack, ref noDefense);
        doubled = _clock() < _attackUpUntil[attacker];
        attack = AdvancedAttack(attacker, doubled ? attack * 2 : attack);
        return true;
    }

    /// <summary>
    /// Above PlayerHitsFillIn's DamagePlayer: the attacker's hit on fill-in <paramref name="place"/>, taken by DamagePlayer.
    /// </summary>
    private void ArmFillInHitOnFillIn(int attacker, int place)
    {
        var power = ReportedPower(attacker);
        var world = FillInWorldWeapon;
        if (power < 0 || !FillInHitAttackOf(attacker, out var attack, out var doubled, out var bases) ||
            !BattleWeaponStats.TryGet(world, out _, out var worldDefense))
        {
            _fillInHitOnFillInsKept++;
            if (FillInHitTracedOnFillIns) FillInHitLineOnFillIn($"p{attacker} -> fill-in p{place} (world weapon {world}): {Move()} power {power}, " +
                $"kept ({Math.Max(1, _maximum[place] / 10)})");
            return;
        }
        var defense = worldDefense + SacrificeAllyBonus(place);
        var (share, shareNote) = ElementShare(attacker);
        var damage = BattleDamage.AfterLife(BattleElementDamage.Apply(BattleDamage.Physical(attack, defense, power), share), _health[place], _maximum[place]);
        ArmNpcStatsHit(place, damage);
        _fillInHitOnFillIns++;
        if (FillInHitTracedOnFillIns) FillInHitLineOnFillIn($"p{attacker} (weapon {Find(attacker)!.WeaponId}, Attack {attack}{(doubled ? " x2" : "")}) -> fill-in " +
            $"p{place} (world weapon {world}, Defense {defense}, Life {_health[place]}/{_maximum[place]}): {Move()} power {power}{shareNote}{bases}, " +
            $"damage {Math.Clamp(damage, 1, ushort.MaxValue)}");
    }

    /// <summary>
    /// Above FillInHitsPlayer's DamagePlayer: fill-in <paramref name="place"/>'s hit on the struck player, taken by DamagePlayer.
    /// </summary>
    private void ArmFillInHitOnPlayer(int place, int target)
    {
        var world = FillInWorldWeapon;
        if (!BattleWeaponStats.TryGet(world, out var worldAttack, out _) || !NpcStatsDefenseOf(target, out var defense, out var guarded))
        {
            _fillInHitOnPlayersKept++;
            if (FillInHitTracedOnPlayers) FillInHitLineOnPlayer($"fill-in p{place} (world weapon {world}) -> p{target}: {Move()} kept " +
                $"({Math.Max(1, _maximum[target] / 10)})");
            return;
        }
        var attack = worldAttack + SacrificeAllyBonus(place);
        var set = FillInHitSet();
        var power = NpcStatsPower(set);
        var damage = BattleDamage.AfterLife(BattleDamage.Physical(attack, defense, power), _health[target], _maximum[target]);
        ArmNpcStatsHit(target, damage);
        _fillInHitOnPlayers++;
        if (FillInHitTracedOnPlayers) FillInHitLineOnPlayer($"fill-in p{place} (world weapon {world}, Attack {attack}, set {set}, {Move()} power {power}) -> " +
            $"p{target} (Defense {defense}{(guarded ? " x2" : "")}, Life {_health[target]}/{_maximum[target]}): {Math.Clamp(damage, 1, ushort.MaxValue)}");
    }

    /// <summary>A line of a fill-in's hit on a player is still written (its text is built only then).</summary>
    private bool FillInHitTracedOnPlayers => _fillInHitLinesOnPlayers < FillInHitTraceLines;

    /// <summary>A line of a player's hit on a fill-in is still written.</summary>
    private bool FillInHitTracedOnFillIns => _fillInHitLinesOnFillIns < FillInHitTraceLines;

    private void FillInHitLineOnPlayer(string line)
    {
        _fillInHitLinesOnPlayers++;
        AuthorityLine($"fill-in hit: {line} [formula {_fillInHitOnPlayers} / kept {_fillInHitOnPlayersKept}].");
    }

    private void FillInHitLineOnFillIn(string line)
    {
        _fillInHitLinesOnFillIns++;
        AuthorityLine($"fill-in hit: {line} [formula {_fillInHitOnFillIns} / kept {_fillInHitOnFillInsKept}].");
    }

    /// <summary>The start line, with what keeps the rule from its effect.</summary>
    internal static string FillInHitStartLine(FillInHitTestingRule rule, DamageTestingRule damage, FillInCombatTestingRule combat, FillInTestingRule fillIns) =>
        rule != FillInHitTestingRule.Formula
            ? "Fill-in hit: Off (a hit between a player and a fill-in takes a tenth of the struck one's Life maximum)."
            : "Fill-in hit: Formula (a hit between a player and a fill-in follows the players' formula: the player's whole Attack against " +
              "the fill-in's Defense, the fill-in's Attack against the player's whole Defense; the fill-in holds its world weapon's Attack, " +
              "Defense and moves, no flask levels" +
              (damage == DamageTestingRule.Formula ? "" : "; no effect: damage is flat") +
              (combat == FillInCombatTestingRule.On ? "" : "; no effect: fillInCombat is off") +
              (fillIns == FillInTestingRule.Off ? "; no effect: fillIns is off" : "") + ").";
}
