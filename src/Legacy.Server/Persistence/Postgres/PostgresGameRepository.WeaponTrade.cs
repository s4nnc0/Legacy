using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository
{
    public WeaponTradeResult TradeWeapons(int accountId, int characterId, DateTimeOffset characterCreatedAt, WeaponTrade trade)
    {
        WeaponTradeChecks.Validate(trade);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, accountId, characterId, characterCreatedAt, forUpdate: true) is null ||
                ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false) is not { } character)
                return new WeaponTradeResult(WeaponTradeOutcome.UnknownCharacter, null, null, []);
            var economy = ReadEconomy(connection, transaction, characterId);
            if (WeaponTradeChecks.Refusal(character, economy, trade) is { } refusal)
                return new WeaponTradeResult(refusal, character, economy, []);

            if (ArsenalCopyId(connection, transaction, characterId) is { } arsenal && trade.Remove.Contains(arsenal))
                DropArsenalRecord(connection, transaction, characterId);
            foreach (var id in trade.Remove)
                DeleteWeapon(connection, transaction, characterId, id);
            var added = new List<WeaponInstance>();
            foreach (var copy in trade.Add)
            {
                var weapon = WeaponInstance.CreateFresh(AllocateWeaponInstanceId(connection, transaction), copy.CatalogId, copy.Rank);
                WriteWeapon(connection, transaction, characterId, weapon);
                added.Add(weapon);
            }
            if (trade.Gold != 0)
            {
                using var gold = new NpgsqlCommand(
                    "insert into character_economy (character_id, gold, legacy_points) values (@c, @g, @p) " +
                    "on conflict (character_id) do update set gold = excluded.gold", connection, transaction);
                gold.Parameters.AddWithValue("c", characterId);
                gold.Parameters.AddWithValue("g", economy.Gold + trade.Gold);
                gold.Parameters.AddWithValue("p", economy.LegacyPoints);
                gold.ExecuteNonQuery();
            }
            TouchCharacter(connection, transaction, characterId);
            return new WeaponTradeResult(WeaponTradeOutcome.Done,
                ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false),
                ReadEconomy(connection, transaction, characterId), added.AsReadOnly());
        });
    }
}
