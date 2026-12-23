using Legacy.Server.Security;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>One account as the administrator sees it.</summary>
public sealed record AccountSummary(int Id, string Username, bool Banned, DateTimeOffset CreatedAt,
    IReadOnlyList<string> Characters);

public sealed partial class PostgresGameRepository
{
    public IReadOnlyList<AccountSummary> ListAccounts() => Read((connection, transaction) =>
    {
        var accounts = new List<AccountSummary>();
        using var command = new NpgsqlCommand(
            "select a.id, a.username, a.is_banned, a.created_at, coalesce(array_agg(c.name order by c.id) " +
            "filter (where c.id is not null), '{}') from accounts a left join characters c on c.account_id = a.id " +
            "group by a.id order by a.id", connection, transaction);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            accounts.Add(new AccountSummary(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2),
                ReadTime(reader, 3), reader.GetFieldValue<string[]>(4)));
        return (IReadOnlyList<AccountSummary>)accounts;
    });

    /// <summary>Sets a new password; false when the account does not exist.</summary>
    public bool SetPassword(string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var credential = PasswordHasher.Create(password);
        return Run((connection, transaction) =>
        {
            using var command = new NpgsqlCommand(
                "update accounts set password_algorithm = @alg, password_iterations = @it, password_salt = @salt, " +
                "password_hash = @hash where lower(username) = lower(@u)", connection, transaction);
            command.Parameters.AddWithValue("alg", credential.Algorithm);
            command.Parameters.AddWithValue("it", credential.Iterations);
            command.Parameters.AddWithValue("salt", credential.Salt);
            command.Parameters.AddWithValue("hash", credential.Hash);
            command.Parameters.AddWithValue("u", username);
            return command.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>A banned account cannot log in; its characters stay.</summary>
    public bool SetBanned(string username, bool banned) => Run((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(
            "update accounts set is_banned = @b where lower(username) = lower(@u)", connection, transaction);
        command.Parameters.AddWithValue("b", banned);
        command.Parameters.AddWithValue("u", username);
        return command.ExecuteNonQuery() == 1;
    });
}
