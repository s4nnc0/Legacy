using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public static class WeaponBasicStats
{
    private static WeaponBasicTestingRule _rule = WeaponBasicTestingRule.Off;

    /// <summary>The rule of every launch afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void Use(WeaponBasicTestingRule rule) =>
        _rule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.weaponBasic must be off or battle.");

    public static WeaponBasicTestingRule Rule => _rule;

    public static bool InBattle => _rule == WeaponBasicTestingRule.Battle;

    /// <summary>The rule's start line.</summary>
    public static string StartLine(WeaponBasicTestingRule rule) => $"Weapon basic: {rule} (" + (rule == WeaponBasicTestingRule.Battle
        ? "the launch adds the seven Basic Value deltas of the battle's weapon copy, the one chosen in Battle Preparations else " +
          "the equipped one, to its participant's gear line: record wire 24..37 of every Arena and Confront bootstrap, so every " +
          "client counts them as it counts wire 298..304, and the server's Attack, Defense, Life and Musou maximum and siege " +
          "Damage of that seat, in the town and in the separate battle process; a loan adds nothing; Campaign and the tutorial " +
          "keep their records; nothing is saved"
        : "the Basic Value deltas of a copy are shown in the Weapon Info only; no battle counts them") + ").";

    /// <summary>The copy's seven Basic Value deltas in the gear line's order (zero without a copy).</summary>
    public static GearStatLine LineOf(WeaponInstance? copy) => copy is null
        ? GearStatLine.Zero
        : new GearStatLine(copy.AttackBaseValueDelta, copy.DamageBaseValueDelta, copy.DefenseBaseValueDelta, copy.LifeBaseValueDelta,
            copy.MusouBaseValueDelta, copy.SpeedBaseValueDelta, copy.JumpAbilityBaseValueDelta)
            + ForgeChiRules.BattleBonus(copy);

    public static ParticipantLoadout? WithBasic(ParticipantLoadout? loadout)
    {
        if (loadout is null)
            return null;
        var copy = WeaponBattleCopy.CopyOf(loadout);
        var basic = LineOf(copy);
        if (copy is null || basic.IsZero)
            return loadout;
        var gear = loadout.Gear + basic;
        ConsoleLog.Info($"Arena launch: {loadout.Character.Name} weapon {loadout.Weapon.CatalogId} copy {copy.Id} basic {basic}: " +
            $"gear line {loadout.Gear} -> {gear}.");
        return loadout with { Gear = gear };
    }
}
