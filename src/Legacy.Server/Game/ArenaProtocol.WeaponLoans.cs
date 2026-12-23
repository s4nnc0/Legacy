using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>Weapon loans in Battle Preparations (<see cref="WeaponLoanPolicy"/>, a testing switch).</summary>
public static partial class ArenaProtocol
{
    private static WeaponLoanPolicy _weaponLoans = WeaponLoanPolicy.None;

    /// <summary>The loans of this server (set once at start; <see cref="WeaponLoanPolicy.None"/> keeps retail behaviour).</summary>
    public static void UseWeaponLoans(WeaponLoanPolicy loans)
    {
        _weaponLoans = loans ?? throw new ArgumentNullException(nameof(loans));
        if (loans.IsOff)
            return;
        ConsoleLog.Info($"Battle Preparations lends {loans.Count} weapon(s) in {loans.Lines.Count} line(s) ({loans.Set})" +
            (loans.Excluded.Count == 0 ? "." : $"; left out: {string.Join(", ", loans.Excluded)}."));
    }

    /// <summary>The page with loans.</summary>
    private static byte[] LoanPage(GameSessionContext session, int sequence, ArenaRoomRegistry.Room room,
        ArenaRoomRegistry.Member member, Character character, ClientWeaponCatalog weapons)
    {
        if (TestingArsenal.OwnedOnlyFor(character))
            return OwnedOnlyWeaponPage(session, sequence, room, member, character, weapons);

        var rows = new List<PreparationWeaponPage.Row>();
        var listed = new HashSet<ushort>();
        var pick = member.Pick;
        var seatWeapon = pick is { HasWeapon: true } ? pick.WeaponCatalogId : character.WeaponId;
        var owned = character.Weapons
            .Where(item => ParticipantLoadout.IsPlayerWeapon(item.CatalogId) &&
                (weapons.TryGetReleased(item.CatalogId, out _) || _weaponLoans.Allows(item.CatalogId)))
            .OrderBy(item => pick is { HasWeapon: true, WeaponInstanceId: not 0 } ? (item.Id == pick.WeaponInstanceId ? 0 : 1)
                : item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
            .ThenBy(item => item.Id)
            .Take(ClientWeaponCatalog.ArmoryStorageCapacity)
            .ToList();
        if (ArmorySlots.Active) owned = character.Weapons.Where(item => ParticipantLoadout.IsPlayerWeapon(item.CatalogId) && (weapons.TryGetReleased(item.CatalogId, out _) || _weaponLoans.Allows(item.CatalogId))).OrderBy(item => pick is { HasWeapon: true, WeaponInstanceId: not 0 } ? (item.Id == pick.WeaponInstanceId ? 0 : 1) : item.Id == character.EquippedWeaponInstanceId ? 0 : 1).ThenBy(item => item.Id).Take(ArmorySlots.Capacity - (pick is { HasWeapon: true, WeaponInstanceId: 0 } && _weaponLoans.Allows(pick.WeaponCatalogId) && weapons.TryGet(pick.WeaponCatalogId, out _) ? 1 : 0)).ToList();
        if (pick is { HasWeapon: true, WeaponInstanceId: 0 } && _weaponLoans.Allows(pick.WeaponCatalogId) &&
            weapons.TryGet(pick.WeaponCatalogId, out var lent))
        {
            rows.Add(PreparationWeaponPage.Loan(lent));
            listed.Add(lent.CatalogId);
        }
        foreach (var instance in owned)
        {
            weapons.TryGet(instance.CatalogId, out var definition);
            rows.Add(new PreparationWeaponPage.Row(instance, definition, false));
            listed.Add(instance.CatalogId);
        }
        var seatLine = _weaponLoans.LineOf(seatWeapon);
        var pivot = weapons.TryGet(seatWeapon, out var seatDefinition) ? seatDefinition.Rank : 0;
        var dropped = 0;
        var arsenal = TestingArsenal.Current.Applies(character);
        foreach (var definition in arsenal ? TestingArsenal.Current.Sample : [])
        {
            if (!listed.Add(definition.CatalogId))
                continue;
            if (rows.Count == PreparationWeaponPage.MaximumRows)
                dropped++;
            else
                rows.Add(PreparationWeaponPage.Loan(definition));
        }
        foreach (var line in arsenal ? [] : _weaponLoans.Lines)
        {
            IEnumerable<ushort> ids = ReferenceEquals(line, seatLine) ? line.Ids.Where(id => id != 0) : [line.AtOrBelow(pivot)];
            foreach (var id in ids)
            {
                if (id == 0 || !listed.Add(id) || !weapons.TryGet(id, out var definition))
                    continue;
                if (rows.Count == PreparationWeaponPage.MaximumRows)
                    dropped++;
                else
                    rows.Add(PreparationWeaponPage.Loan(definition));
            }
        }
        var (packet, tokens) = PreparationWeaponPage.Build(sequence, rows, status: WeaponArsenal.Status);
        ArenaRoomRegistry.Issue(member, tokens);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations weapons: {rows.Count(row => !row.Loan)} own, " +
            $"{rows.Count(row => row.Loan)} lent ({(arsenal ? "the testing arsenal" : "by line")}, seat weapon {seatWeapon}, " +
            $"level {pivot + 1}, Status {WeaponArsenal.Status})" +
            (dropped == 0 ? "." : $"; {dropped} over the client's {PreparationWeaponPage.MaximumRows} rows left out."));
        return packet;
    }

    private static byte[] OwnedOnlyWeaponPage(GameSessionContext session, int sequence, ArenaRoomRegistry.Room room,
        ArenaRoomRegistry.Member member, Character character, ClientWeaponCatalog weapons)
    {
        var preferred = member.Pick is { HasWeapon: true, WeaponInstanceId: > 0 } pick ? pick.WeaponInstanceId : 0;
        var rows = TestingArsenal.Rows(character, weapons, out var dropped, preferred);
        var capacity = Math.Min(ArmorySlots.Capacity, PreparationWeaponPage.MaximumRows);
        if (rows.Count > capacity)
        {
            dropped += rows.Count - capacity;
            rows.RemoveRange(capacity, rows.Count - capacity);
        }
        var (packet, tokens) = PreparationWeaponPage.Build(sequence, rows, status: WeaponArsenal.Status);
        ArenaRoomRegistry.Issue(member, tokens);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations weapons: {rows.Count} stored, 0 lent " +
            $"(owned-only, Status {WeaponArsenal.Status})" + (dropped == 0 ? "." : $"; {dropped} left out."));
        return packet;
    }
}
