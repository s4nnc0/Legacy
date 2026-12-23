using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>
/// The banned accounts for <see cref="Game.BanEnforcement"/>: one read-only statement in its own transaction, the same way as every other
/// read.
/// </summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The ids of the banned accounts, at most <paramref name="limit"/> of them, smallest first.</summary>
    internal IReadOnlyCollection<int> ReadBannedAccountIds(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return Read((connection, transaction) =>
        {
            using var command = new NpgsqlCommand(
                "select id from accounts where is_banned order by id limit @n", connection, transaction);
            command.Parameters.AddWithValue("n", limit);
            using var reader = command.ExecuteReader();
            var ids = new List<int>();
            while (reader.Read())
                ids.Add(reader.GetInt32(0));
            return (IReadOnlyCollection<int>)ids;
        });
    }
}
