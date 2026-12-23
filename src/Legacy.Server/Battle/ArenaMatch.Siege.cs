using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static SiegeTestingRule _siegeRule = SiegeTestingRule.Flat;
    private int _siegeTrace;
    private const int SiegeTraceLines = 60;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseSiegeRule(SiegeTestingRule rule) => _siegeRule = rule;

    public static SiegeTestingRule SiegeRule => _siegeRule;

    /// <summary>The Advanced Upgrade type in force for the participant, 0 for none.</summary>
    private byte AdvanceInForce(int participant) =>
        participant is < 0 or >= ArenaBattleCodec.RoleCount ? (byte)0
            : BattleAdvanceStats.InForce(_clock() < _advanceUntil[participant], _advanceType[participant],
                Find(participant) is { } player ? SpecialItemOf(player) : (ushort)0);

    private bool SacrificeExempt => BattleAdvanceStats.SacrificeExempt(Rules.Mode, ArenaBattleCodec.ConfrontMeleeType, 0);

    /// <summary>Attack after its ×2 timer with the running advance.</summary>
    private int AdvancedAttack(int participant, int attack) =>
        BattleAdvanceStats.Attack(attack, AdvanceInForce(participant), _health[participant], SacrificeExempt);

    /// <summary>Defense after its ×2 timer with the running advance.</summary>
    private int AdvancedDefense(int participant, int defense) =>
        BattleAdvanceStats.Defense(defense, AdvanceInForce(participant), _health[participant], SacrificeExempt);

    private int SacrificeAllyBonus(int participant)
    {
        if (SacrificeExempt || participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return 0;
        for (var other = participant & 1; other < ArenaBattleCodec.RoleCount; other += 2)
            if (other != participant && AdvanceInForce(other) == BattleAdvanceStats.Sacrifice)
                return BattleAdvanceStats.SacrificeAllyGain;
        return 0;
    }

    /// <summary>The advances of a hit for the damage trace, empty when neither side has one.</summary>
    private string AdvanceNote(int attacker, int target)
    {
        var (mine, theirs) = (AdvanceInForce(attacker), AdvanceInForce(target));
        return mine == 0 && theirs == 0 ? "" : $", advance p{attacker} {mine} / p{target} {theirs}";
    }

    /// <summary>What a player's hit takes from an urn or an archer platform.</summary>
    private ushort StructureHitDamage(int participant)
    {
        if (_siegeRule != SiegeTestingRule.Formula || Find(participant) is not { } player ||
            !BattleWeaponStats.TryGetSiege(player.WeaponId, out var damage, out var tenths))
            return Scaled(participant, -1, StructureDamage);
        var advance = AdvanceInForce(participant);
        var item = ItemDamage(participant);
        damage = BattleAdvanceStats.Damage(damage + TemperBonus(participant, TemperStat.Damage) + item + GearOf(participant).Damage,
            advance, _health[participant]);
        tenths += TemperOf(participant).DamageCap;
        var hit = (ushort)Math.Clamp(BattleSiegeDamage.PerHit(damage, tenths), 1, ushort.MaxValue);
        if (_siegeTrace++ < SiegeTraceLines)
            ConsoleLog.Info($"Arena match {Id}: siege p{participant} (weapon {player.WeaponId}, Damage {damage}, multiplier " +
                $"{tenths / 10}.{tenths % 10}{(item != 0 ? $", item +{item}" : "")}{(advance != 0 ? $", advance {advance}" : "")}): {hit} a hit.");
        return hit;
    }

    /// <summary>The damage the participant's next structure hit takes.</summary>
    internal ushort StructureHitDamageOf(int participant) { lock (_gate) return StructureHitDamage(participant); }
}
