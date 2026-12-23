using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>
/// The weapon record each launched participant carries (<see cref="WeaponTemperRecord"/>, the eleven world bytes after its weapon id),
/// frozen with the loadout.
/// </summary>
public static partial class ArenaProtocol
{
    private static TemperTestingRule _temperRule = TemperTestingRule.Off;

    /// <summary>The rule of every launch afterwards (set once at start).</summary>
    public static void UseTemperRule(TemperTestingRule rule) => _temperRule = rule;

    public static TemperTestingRule TemperRule => _temperRule;

    internal static ParticipantLoadout? WithTemper(ParticipantLoadout? loadout, Character character) =>
        loadout is null || _temperRule == TemperTestingRule.Off ? loadout : loadout with { Temper = TemperOf(loadout, character, _temperRule) };

    internal static WeaponTemperRecord TemperOf(ParticipantLoadout loadout, Character character, TemperTestingRule rule)
    {
        var weapon = loadout.Weapon;
        var instanceId = loadout.WeaponInstanceId != 0 ? loadout.WeaponInstanceId : character.EquippedWeaponInstanceId;
        var copy = loadout.IsLoan ? null
            : character.Weapons.FirstOrDefault(item => item.Id == instanceId && item.CatalogId == weapon.CatalogId);
        copy ??= WeaponInstance.CreateFresh(1, weapon.CatalogId, Math.Min(weapon.Rank, (byte)5));
        Span<byte> rises = stackalloc byte[5];
        var record = BattleWeaponStats.TryGetRises(weapon.CatalogId, rises)
            ? WeaponTemperRecord.From(copy, rises)
            : WeaponTemperRecord.From(copy);
        if (BlacksmithSpecialGain.Rises) record = BlacksmithSpecialGain.WithSpecials(record, copy);
        if (rule == TemperTestingRule.Spread && copy.UsedTemperPoints == 0)
        {
            var (life, musou, attack, damage, defense) = WeaponTemperRecord.SpreadCapacity(copy.MaximumTemperCapacity);
            record = record.WithCaps(life, musou, attack, damage, defense);
        }
        if (WeaponTemperFill.On && rule == TemperTestingRule.Spread && copy.UsedTemperPoints > 0) record = WeaponTemperFill.Apply(record, copy);
        return record;
    }
}
