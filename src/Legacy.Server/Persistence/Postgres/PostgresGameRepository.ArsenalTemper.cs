using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary><see cref="Configuration.ArsenalTemperTestingRule.Keep"/> in PostgreSQL.</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>Under Keep, whether <paramref name="weaponId"/> is the character's arsenal copy.</summary>
    private static bool IsServicedArsenalCopy(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        int weaponId) =>
        ArsenalTemperPolicy.Keeps && ArsenalCopyId(connection, transaction, characterId) == weaponId;

    private static int WeaponCount(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        using var command = new NpgsqlCommand("select count(*) from weapons where character_id = @c", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        return checked((int)(long)command.ExecuteScalar()!);
    }
}
