using Legacy.Server.Runtime;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The data source of the kick's name lookup (<see cref="GameControl"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>A data source of its own for the kick's name lookup.</summary>
    internal NpgsqlDataSource CreateGameControlSource() => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_connectionString)
    {
        MinPoolSize = 0,
        MaxPoolSize = 1,
        Timeout = 5,
        CommandTimeout = 5,
    }.ConnectionString);
}

/// <summary>
/// The kick's target: a character name first (the key the store keeps unique, <see cref="NameKeys.Of"/>), then an account name (the unique
/// lower(username)); then the account's name and characters.
/// </summary>
internal sealed class PostgresControlTargets(NpgsqlDataSource source) : IControlTargets
{
    public ControlTarget? Find(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        using var connection = source.OpenConnection();
        int? accountId = null;
        if (Login.SameName.Retail)
        {
            var holder = Game.NameOrigin.Resolve(key => PostgresGameRepository.ReadNameHolders(connection, null, key), name, 0, mayBeCut: false, out var several);
            if (several.Select(item => item.AccountId).Distinct().Count() > 1)
                return new ControlTarget(0, "", []) { Several = Game.NameOrigin.Listed(several) };
            accountId = holder?.AccountId ?? (several.Count > 0 ? several[0].AccountId : null);
        }
        else
        using (var character = new NpgsqlCommand("select account_id from characters where name_key = @k limit 1", connection))
        {
            character.Parameters.AddWithValue("k", NameKeys.Of(name));
            if (character.ExecuteScalar() is int id)
                accountId = id;
        }
        if (accountId is null)
        {
            using var account = new NpgsqlCommand("select id from accounts where lower(username) = lower(@u) limit 1", connection);
            account.Parameters.AddWithValue("u", name);
            if (account.ExecuteScalar() is int id)
                accountId = id;
        }
        if (accountId is not { } found)
            return null;
        using var details = new NpgsqlCommand(
            "select a.username, coalesce(array_agg(c.id order by c.id) filter (where c.id is not null), '{}') " +
            "from accounts a left join characters c on c.account_id = a.id where a.id = @id group by a.id", connection);
        details.Parameters.AddWithValue("id", found);
        using var reader = details.ExecuteReader();
        return reader.Read() ? new ControlTarget(found, reader.GetString(0), reader.GetFieldValue<int[]>(1)) : null;
    }

    public void Dispose() => source.Dispose();
}
