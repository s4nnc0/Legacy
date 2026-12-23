using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>
/// A session of this storage's own data source for a caller that keeps it open: the single-writer lock of
/// <see cref="Gateway.SingleWriterLock"/> lives as long as its session.
/// </summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>Opens one connection of the storage's pool; the caller owns it until it disposes it.</summary>
    internal NpgsqlConnection OpenSession() => _data.OpenConnection();
}
