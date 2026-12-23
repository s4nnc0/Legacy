using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static partial class ArenaProtocol
{
    /// <summary>The weapon record of a seat as the launch would freeze it.</summary>
    internal static WeaponTemperRecord RoomTemperOf(Character character, ArenaRoomRegistry.SeatPick? pick)
    {
        ArgumentNullException.ThrowIfNull(character);
        var rule = _temperRule;
        if (rule == TemperTestingRule.Off)
            return default;
        var chosen = character;
        var instanceId = 0;
        var loan = false;
        if (pick is { HasWeapon: true } && ChosenWeapon(character, pick, out instanceId, out loan) is { } carried)
            chosen = carried;
        if (FreezeLoadout(chosen, 0, []) is not { } loadout)
            return default;
        if (pick is not null)
            loadout = loadout with
            {
                WeaponInstanceId = loadout.Weapon.CatalogId == pick.WeaponCatalogId ? instanceId : 0,
                IsLoan = loan && loadout.Weapon.CatalogId == pick.WeaponCatalogId,
            };
        return TemperOf(loadout, character, rule);
    }

    /// <summary>The character with the weapon a seat's pick carries into the launch.</summary>
    private static Character? ChosenWeapon(Character character, ArenaRoomRegistry.SeatPick pick, out int instanceId, out bool loan)
    {
        instanceId = 0;
        loan = false;
        if (pick.WeaponInstanceId == 0 && _weaponLoans.Allows(pick.WeaponCatalogId))
        {
            loan = true;
            return character with { WeaponId = pick.WeaponCatalogId };
        }
        if (character.Weapons.Any(item => item.Id == pick.WeaponInstanceId && item.CatalogId == pick.WeaponCatalogId))
        {
            instanceId = pick.WeaponInstanceId;
            return character with { WeaponId = pick.WeaponCatalogId };
        }
        return null;
    }
}
