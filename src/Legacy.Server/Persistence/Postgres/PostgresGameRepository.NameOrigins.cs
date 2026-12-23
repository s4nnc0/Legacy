using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The PostgreSQL side of <see cref="NameOrigins"/>.</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The advisory lock the index is exchanged under ("NAMEORIG").</summary>
    private const long NameIndexLockKey = 0x4E414D454F524947;

    internal const string NameIndex = "characters_name_key", NameOriginIndex = "characters_name_origin_key";

    internal const string NameHoldersSql =
        "select account_id, id, name, origin, server_id from characters where name_key = @k order by id limit @n";

    internal IReadOnlyList<NameHolder>? NameHolders(string name) => IsValidCharacterName(name)
        ? Run((connection, transaction) => ReadNameHolders(connection, transaction, name))
        : null;

    internal static IReadOnlyList<NameHolder> ReadNameHolders(NpgsqlConnection connection, NpgsqlTransaction? transaction, string name)
    {
        using var command = new NpgsqlCommand(NameHoldersSql, connection, transaction);
        command.Parameters.AddWithValue("k", NameKeys.Of(name));
        command.Parameters.AddWithValue("n", NameOrigins.MaximumHolders);
        using var reader = command.ExecuteReader();
        var holders = new List<NameHolder>();
        while (reader.Read())
            holders.Add(new NameHolder(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3), reader.GetInt16(4)));
        return holders;
    }

    internal Character? CreateAtOrigin(int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        CreateCharacter(accountId, appearance, maximumCharacters, atOrigin: true);

    /// <summary>Every account, its characters as "name.text" (<c>account-list</c> under testing.sameName retail).</summary>
    internal IReadOnlyList<AccountSummary> ListAccountsWithOrigins()
    {
        var accounts = ListAccounts();
        var shown = Read((connection, transaction) =>
        {
            using var command = new NpgsqlCommand("select account_id, name, origin, server_id from characters order by id", connection, transaction);
            using var reader = command.ExecuteReader();
            var names = new List<(int Account, string Name)>();
            while (reader.Read())
                names.Add((reader.GetInt32(0), Game.OriginSuffix.Qualified(reader.GetString(1), reader.GetInt16(2), reader.GetInt16(3))));
            return names.ToLookup(item => item.Account, item => item.Name);
        });
        return [.. accounts.Select(account => account with { Characters = [.. shown[account.Id]] })];
    }

    /// <summary>Retail: the unique index on the name becomes one on the name and the origin, unless it is that already.</summary>
    internal void PrepareNameIndex(bool retail)
    {
        using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_connectionString)
        {
            MinPoolSize = 0,
            MaxPoolSize = 1,
            Timeout = 15,
            CommandTimeout = 120,
        }.ConnectionString);
        try
        {
            using var connection = source.OpenConnection();
            if (IndexExists(connection, null, NameOriginIndex) == retail && (!retail || !IndexExists(connection, null, NameIndex)))
                return;
            using var transaction = connection.BeginTransaction();
            // The exchange waits at most this long for the table: a start never hangs behind another session's lock.
            Execute("set local lock_timeout = '10s'");
            using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
            {
                hold.Parameters.AddWithValue("key", NameIndexLockKey);
                hold.ExecuteNonQuery();
            }
            Execute("lock table characters in access exclusive mode");
            if (retail)
            {
                Execute($"create unique index if not exists {NameOriginIndex} on characters (name_key, origin)");
                Execute($"drop index if exists {NameIndex}");
                transaction.Commit();
                ConsoleLog.Info($"Same name: the database's unique index of a name ({NameIndex}) is replaced by one of a name and its " +
                    $"origin ({NameOriginIndex}). A server built before this rule still starts on this database, but it no longer guards " +
                    "against two creations of one name at the same moment, and where several characters have one name its lookups by name " +
                    "take any of them.");
                return;
            }
            using (var count = new NpgsqlCommand(
                "select count(*) from (select 1 from characters group by name_key having count(*) > 1) names", connection, transaction))
            {
                if ((long)count.ExecuteScalar()! is > 0 and var shared)
                {
                    ConsoleLog.Warning($"Same name: {shared} name(s) of this database have several characters, made under testing.sameName " +
                        $"retail; the unique index of a name ({NameIndex}) cannot come back. A taken name is still refused, by the check " +
                        "before the creation.");
                    return;
                }
            }
            Execute($"create unique index if not exists {NameIndex} on characters (name_key)");
            Execute($"drop index if exists {NameOriginIndex}");
            transaction.Commit();
            ConsoleLog.Info($"Same name: the unique index of a name ({NameIndex}) is back in the database.");

            void Execute(string sql)
            {
                using var command = new NpgsqlCommand(sql, connection, transaction);
                command.ExecuteNonQuery();
            }
        }
        catch (NpgsqlException exception)
        {
            if (retail)
                throw new IOException($"PostgreSQL: the unique index of a name and its origin cannot be made: {exception.Message}", exception);
            ConsoleLog.Warning($"Same name: the database's index of names was not looked at ({exception.GetType().Name}).");
        }
    }

    private static bool IndexExists(NpgsqlConnection connection, NpgsqlTransaction? transaction, string name)
    {
        using var command = new NpgsqlCommand("select 1 from pg_index i join pg_class c on c.oid = i.indexrelid " +
            "where i.indrelid = 'characters'::regclass and i.indisunique and i.indisvalid and c.relname = @n", connection, transaction);
        command.Parameters.AddWithValue("n", name);
        return command.ExecuteScalar() is not null;
    }
}
