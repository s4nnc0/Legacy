using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>
/// The equipment a launched room's participants carry into the battle, frozen at the launch (<see cref="ParticipantLoadout"/>): the
/// catalogs are the shared, read-only client tables loaded once at start.
/// </summary>
public static partial class ArenaProtocol
{
    private static ClientWeaponCatalog? _weaponCatalog;
    private static ClientGearCatalog? _gearCatalog;

    /// <summary>The client's weapon and gear tables (set once at start).</summary>
    public static void UseCatalogs(ClientWeaponCatalog weapons, ClientGearCatalog gear)
    {
        _weaponCatalog = weapons ?? throw new ArgumentNullException(nameof(weapons));
        _gearCatalog = gear ?? throw new ArgumentNullException(nameof(gear));
        ParticipantLoadout.UseTable(weapons);
    }

    /// <summary>The frozen loadout of a launching participant; null when the catalogs are not configured.</summary>
    private static ParticipantLoadout? FreezeLoadout(Character character, int participant, List<string> notes)
    {
        if (_weaponCatalog is not { IsEmpty: false } weapons || _gearCatalog is not { } gear)
            return null;
        var loadout = ParticipantLoadout.Freeze(character, weapons, gear, out var note);
        if (note is not null)
            notes.Add($"p{participant} ({character.Name}): {note}");
        return loadout;
    }

    private static void LogLoadouts(ArenaRoomRegistry.Room room, IReadOnlyList<ArenaParticipant> participants, List<string> notes)
    {
        if (participants.All(item => item.Loadout is null))
            return;
        ConsoleLog.Info($"Game: room 0x{room.Id:X8} loadouts frozen at the launch: " +
            string.Join(", ", participants.Select(item => item.Loadout is { } loadout
                ? $"p{item.Index} weapon {loadout.Weapon.CatalogId} (Life {loadout.Life})" +
                  (loadout.WeaponInstanceId != 0 ? $" copy {loadout.WeaponInstanceId}" : "") +
                  (loadout.IsLoan ? " (loan)" : "") +
                  (loadout.SpecialItemId != 0 ? $" special {loadout.SpecialItemId}" : "") +
                  (loadout.SupportItemId != 0 ? $" support {loadout.SupportItemId}" : "")
                : $"p{item.Index} not frozen")) +
            (notes.Count == 0 ? "." : $"; replaced: {string.Join("; ", notes)}."));
    }
}
