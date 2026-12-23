using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The data source of the login IP history (<see cref="Login.LoginIpHistory"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>A data source of its own for the login IP history.</summary>
    internal NpgsqlDataSource CreateLoginIpHistorySource() => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_connectionString)
    {
        MinPoolSize = 0,
        MaxPoolSize = 1,
        Timeout = 10,
        CommandTimeout = 30,
    }.ConnectionString);
}
