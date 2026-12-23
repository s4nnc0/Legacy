using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>A weapon service (<see cref="IWeaponServiceRepository"/>): the copy and the price in one transaction.</summary>
public sealed partial class PostgresGameRepository : IWeaponServiceRepository
{
    public WeaponServiceResult ApplyWeaponService(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        WeaponInstance expected, WeaponInstance updated, WeaponServiceCharge charge)
    {
        WeaponServiceChecks.Validate(expected, updated, charge);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null)
                return new WeaponServiceResult(WeaponServiceOutcome.UnknownCharacter, null, null);
            var economy = ReadEconomy(connection, transaction, characterId);
            var weapon = ReadOneWeapon(connection, transaction, characterId, expected.Id);
            if (weapon is null)
                return new(WeaponServiceOutcome.WeaponGone, null, economy);
            if (weapon != expected)
                return new(WeaponServiceOutcome.WeaponChanged, weapon, economy);
            if (charge.Gold > economy.Gold)
                return new(WeaponServiceOutcome.InsufficientGold, weapon, economy);
            if (charge.LegacyPoints > economy.LegacyPoints)
                return new(WeaponServiceOutcome.InsufficientLegacyPoints, weapon, economy);
            if (charge.Items.Any(item => economy.QuantityOf(item.ItemId) < item.Quantity))
                return new(WeaponServiceOutcome.NotEnoughItems, weapon, economy);
            var arsenalCopy = IsServicedArsenalCopy(connection, transaction, characterId, expected.Id);
            if (Game.ArmorySlots.Active) { if (arsenalCopy && WeaponCount(connection, transaction, characterId) >= Game.ArmorySlots.Capacity) return new WeaponServiceResult(WeaponServiceOutcome.ArmoryFull, weapon, economy); } else
            if (arsenalCopy && !ArsenalTemperPolicy.HasRoom(WeaponCount(connection, transaction, characterId)))
                return new(WeaponServiceOutcome.ArmoryFull, weapon, economy);

            var items = economy.Items.ToDictionary(item => item.ItemId,
                item => item.Quantity - (charge.Items.FirstOrDefault(taken => taken.ItemId == item.ItemId)?.Quantity ?? 0));
            WriteEconomy(connection, transaction, characterId, economy.Gold - charge.Gold, economy.LegacyPoints - charge.LegacyPoints,
                items);
            WriteWeapon(connection, transaction, characterId, updated);
            if (arsenalCopy)
                DropArsenalRecord(connection, transaction, characterId);
            TouchCharacter(connection, transaction, characterId);
            return new(WeaponServiceOutcome.Applied, updated, ReadEconomy(connection, transaction, characterId), arsenalCopy);
        });
    }

    private static WeaponInstance? ReadOneWeapon(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        int weaponId)
    {
        using var command = new NpgsqlCommand(
            $"select {WeaponColumns} from weapons where character_id = @c and id = @w", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("w", weaponId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWeapon(reader, 0) : null;
    }
}
