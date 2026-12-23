using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

/// <summary>What a launch freezes of a participant's weapon copy beyond its catalog id.</summary>
public static class WeaponBattleCopy
{
    /// <summary>
    /// The copy the loadout carries into the battle: the copy chosen in Battle Preparations, else the equipped copy, when it is a copy of
    /// the loadout's weapon.
    /// </summary>
    public static WeaponInstance? CopyOf(ParticipantLoadout loadout)
    {
        ArgumentNullException.ThrowIfNull(loadout);
        if (loadout.IsLoan)
            return null;
        var character = loadout.Character;
        var instanceId = loadout.WeaponInstanceId != 0 ? loadout.WeaponInstanceId : character.EquippedWeaponInstanceId;
        if (instanceId == 0)
            return null;
        foreach (var item in character.Weapons)
            if (item.Id == instanceId && item.CatalogId == loadout.Weapon.CatalogId)
                return item;
        return null;
    }

    /// <summary>The loadout with what the rules carry of its copy.</summary>
    public static ParticipantLoadout? Freeze(ParticipantLoadout? loadout)
    {
        if (loadout is null)
            return null;
        var frozen = loadout;
        if (WeaponEmblems.On)
        {
            var copy = CopyOf(loadout);
            frozen = frozen with { Emblem1 = WeaponEmblems.Emblem1Of(copy), Emblem6 = WeaponEmblems.Emblem6Of(copy) };
        }
        if (ArenaMatch.WeaponElementOn && WeaponImbue.Of(loadout) is { Type: > 0 } element)
            frozen = frozen with { WeaponElement = element };
        return frozen;
    }

    /// <summary>The launch line of the battle copies (under testing.weaponEmblems or testing.weaponElement on).</summary>
    public static string LaunchLine(int roomId, IEnumerable<ArenaParticipant> participants)
    {
        ArgumentNullException.ThrowIfNull(participants);
        return $"Game: room 0x{roomId:X8} battle copies frozen at the launch: " + string.Join(", ", participants.Select(item =>
            item.Loadout is not { } loadout
                ? $"p{item.Index} not frozen"
                : $"p{item.Index} weapon {loadout.Weapon.CatalogId} " +
                  (loadout.IsLoan ? "(loan)" : CopyOf(loadout) is { } copy ? $"copy {copy.Id}" : "(no copy)") +
                  (WeaponEmblems.On ? $" emblems {WeaponEmblems.NameOf(loadout.Emblem1)}/{WeaponEmblems.NameOf(loadout.Emblem6)}" : "") +
                  (ArenaMatch.WeaponElementOn
                      ? loadout.WeaponElement is { } element
                          ? $" element {element.Type} level {element.Level} bars {element.Bars}"
                          : " no element"
                      : ""))) + ".";
    }
}
