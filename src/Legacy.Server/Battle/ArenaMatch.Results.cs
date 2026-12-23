namespace Legacy.Server.Battle;

/// <summary>The Results "weapon / item" line under each name: row wire +64 the weapon and +66 the item.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>Rows of item table 6.</summary>
    public const int ItemTableRows = 937;

    /// <summary>The frozen weapon, or the Bronze Spear for anything that is not a player weapon.</summary>
    internal static ushort ResultsWeaponOf(ArenaParticipant participant)
    {
        var weapon = participant.Loadout?.Weapon.CatalogId ?? participant.WeaponId;
        return ParticipantLoadout.IsPlayerWeapon(weapon) ? weapon : ParticipantLoadout.FallbackWeapon;
    }

    /// <summary>The frozen special item (the item the player took into the battle), 0 for none.</summary>
    internal static ushort ResultsItemOf(ArenaParticipant participant) =>
        participant.Loadout?.SpecialItemId is { } item and < ItemTableRows ? item : (ushort)0;
}
