using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static ElementDamageTestingRule _elementDamageRule = ElementDamageTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseElementDamageRule(ElementDamageTestingRule rule) => _elementDamageRule = rule;

    public static ElementDamageTestingRule ElementDamageRule => _elementDamageRule;

    /// <summary>The level of <paramref name="element"/> the attacker carries: its orb's, one more in its own base of it.</summary>
    private int ElementLevel(int attacker, int element)
    {
        var (orb, orbLevel) = BattleItemElements.Of(Find(attacker)?.Loadout?.SpecialItemId ?? 0);
        var level = orb == element ? orbLevel : 0;
        if (BaseHitElement(attacker).Element == element)
            level++;
        if (WeaponElementOn) return level + SkillElementLevel(attacker, element) + WeaponElementLevel(attacker, element);
        return level + SkillElementLevel(attacker, element);
    }

    /// <summary>The share of the reported hit in thousandths, and the note for the damage trace.</summary>
    private (int Permille, string Note) ElementShare(int attacker, int target = -1)
    {
        if (_elementDamageRule == ElementDamageTestingRule.Off || _reportedHit is not { } hit)
            return (0, "");
        if ((hit.Flags & ElementHitFlag) != 0 && !CounterWithoutElement(attacker, hit.Flags) &&
            ElementOf(attacker, hit, describe: false) is { Element: > 0 } fired && BattleElementDamage.BasePermille(fired.Element) > 0)
        {
            var resisted = ResistedLevels(target, fired.Element);
            var level = Math.Max(0, ElementLevel(attacker, fired.Element) - resisted);
            var permille = BattleElementDamage.BasePermille(fired.Element) * level;
            if (WeatherDamageOn && level > 0 && BattleWeather.SharePermille(fired.Element, _weather) != 1000)
                return WeatherShare(fired.Element, level, resisted, permille, target >= 0 ? PlayerDamageTraced : DamageTraced);
            var traced = target >= 0 ? PlayerDamageTraced : DamageTraced;
            return permille > 0
                ? (permille, traced ? $", element {fired.Element} level {level}{(resisted > 0 ? $" (gear -{resisted})" : "")} x {1000 + permille}/1000" : "")
                : (0, resisted > 0 && traced ? $", element {fired.Element} resisted by {resisted} gear piece(s)" : "");
        }
        var item = Find(attacker)?.Loadout?.SpecialItemId ?? 0;
        if (_clock() < _advanceUntil[attacker] && _advanceType[attacker] == PhoenixAdvanceType &&
            !BattleItemElements.IsSpiritOrSoul(item) && BattleItemElements.Of(item).Element == 0 && BaseHitElement(attacker).Element == 0)
            return (BattleElementDamage.PhoenixWithoutElementPermille, ", Phoenix without an element x 1.25");
        return (0, "");
    }
}
