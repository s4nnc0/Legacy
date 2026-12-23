using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The damage of a player's hit (<see cref="DamageTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static DamageTestingRule _damageRule = DamageTestingRule.Flat;
    private int _damageTrace;
    private const int DamageTraceLines = 300;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseDamageRule(DamageTestingRule rule) => _damageRule = rule;

    public static DamageTestingRule DamageRule => _damageRule;

    private int ReportedPower(int attacker)
    {
        if (_reportedHit is not { } hit || _seats[attacker] is not { Musou: { } gauge })
            return -1;
        // A melee report names a motion of 150 or more; a lower motion has no power row.
        if (hit.AttackId >= ClientHitDetail.NoAttack && hit.Motion < 150)
            return -1;
        if (SpiritMovesOn && SpiritSetOf(attacker) is >= 0 and var spiritSet) return BattleMusouPower.Of(spiritSet, hit);
        return BattleMusouPower.Of(gauge.ActionSet, hit);
    }

    private ushort DamageToPlayer(int attacker, int target)
    {
        _vorpal = VorpalOf(attacker, target);
        var flat = (ushort)VorpalFloor(Scaled(attacker, target, FlatTenthOf(target)));
        if (_damageRule != DamageTestingRule.Formula)
            return flat;
        var power = ReportedPower(attacker);
        var attack = 0;
        var defense = 0;
        var striker = Find(attacker);
        var struck = Find(target);
        var missing = power < 0 ? "power unknown"
            : striker is null || struck is null ? "no such participant"
            : !BattleWeaponStats.TryGet(striker.WeaponId, out attack, out _) ? $"no stats for weapon {striker.WeaponId}"
            : !BattleWeaponStats.TryGet(struck.WeaponId, out _, out defense) ? $"no stats for weapon {struck.WeaponId}"
            : "";
        if (missing.Length > 0 || striker is null || struck is null)
        {
            if (PlayerDamageTraced) TracePlayerDamage($"p{attacker} -> p{target}: {Move()} power {power}, {missing}, flat {flat}");
            return flat;
        }
        attack += TemperBonus(attacker, TemperStat.Attack) + ItemAttack(attacker) + SacrificeAllyBonus(attacker) + GearOf(attacker).Attack;
        defense += TemperBonus(target, TemperStat.Defense) + ItemDefense(target) + SacrificeAllyBonus(target) + GearOf(target).Defense;
        var bases = WithBaseStats(attacker, target, ref attack, ref defense);
        var now = _clock();
        var doubled = now < _attackUpUntil[attacker];
        var guarded = now < _defenseUpUntil[target];
        var (share, shareNote) = ElementShare(attacker, target);
        var physical = VorpalFloor(BattleElementDamage.Apply(BattleDamage.Physical(AdvancedAttack(attacker, doubled ? attack * 2 : attack),
            AdvancedDefense(target, guarded ? defense * 2 : defense), power), share));
        var damage = BattleDamage.AfterLife(physical, _health[target], _maximum[target]);
        if (PlayerDamageTraced) TracePlayerDamage($"p{attacker} (weapon {striker.WeaponId}, Attack {attack}{(doubled ? " x2" : "")}) -> p{target} (weapon " +
            $"{struck.WeaponId}, Defense {defense}{(guarded ? " x2" : "")}, Life {_health[target]}/{_maximum[target]}): {Move()} " +
            $"power {power}{(_vorpal is { } vorpal ? $", vorpal minimum {vorpal.Minimum}" : "")}{shareNote}{bases}{AdvanceNote(attacker, target)}, damage {damage}");
        return (ushort)Math.Min(damage, ushort.MaxValue);
    }

    private ushort DamageToNpcBeforeBase(int attacker, ushort role)
    {
        _vorpal = VorpalOf(attacker, -1);
        var flat = Scaled(attacker, -1, ArenaNpcField.PlayerDamage);
        if (_damageRule != DamageTestingRule.Formula)
            return flat;
        var power = ReportedPower(attacker);
        if (power < 0)
        {
            if (DamageTraced) TraceDamage($"p{attacker} -> NPC role {role}: {Move()} power unknown, flat {flat}");
            return flat;
        }
        var (share, shareNote) = ElementShare(attacker);
        var damage = power == 0 ? (ushort)0 : Scaled(attacker, -1, BattleElementDamage.Apply(ArenaNpcField.PlayerDamage * power / 10, share));
        if (_npcStats == NpcStatsTestingRule.Retail && power > 0) damage = NpcStatsDamageOn(attacker, role, power, share, damage);
        if (DamageTraced) TraceDamage($"p{attacker} -> NPC role {role} (Life {_npcs.HealthOf(role)}): {Move()} power {power}{shareNote}, damage {damage}");
        return damage;
    }

    private string Move() => _reportedHit is not { } hit ? "no detail,"
        : hit.AttackId < ClientHitDetail.NoAttack ? $"motion {hit.Motion} attack {hit.AttackId},"
        : $"motion {hit.Motion} melee,";

    /// <summary>A damage line is still written (the strings of a hit are built only then).</summary>
    private bool DamageTraced => _damageTrace < DamageTraceLines;

    private void TraceDamage(string message)
    {
        if (_damageTrace++ < DamageTraceLines)
            ConsoleLog.Info($"Arena match {Id}: damage {message}.");
    }
}
