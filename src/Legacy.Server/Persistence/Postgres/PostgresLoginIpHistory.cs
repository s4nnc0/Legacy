using System.Net;
using Legacy.Server.Login;
using Npgsql;
using NpgsqlTypes;

namespace Legacy.Server.Persistence.Postgres;

internal sealed class PostgresLoginIpHistory(NpgsqlDataSource data) : ILoginIpHistoryStore
{
    /// <summary>The table's name.</summary>
    public const string Table = "login_ip_history";

    /// <summary>The longest a statement may run, in seconds.</summary>
    private const int CommandSeconds = 30;

    private const string EnsureSql = """
        create table if not exists login_ip_history (
            id bigint generated always as identity primary key,
            account_id integer not null,
            ip inet not null,
            at timestamptz not null default now()
        );
        create index if not exists login_ip_history_account_at on login_ip_history (account_id, at desc);
        create index if not exists login_ip_history_ip_at on login_ip_history (ip, at desc);
        create index if not exists login_ip_history_at on login_ip_history (at);
        """;

    private const string InsertSql = "insert into login_ip_history (account_id, ip, at) select * from unnest(@a, @i, @t)";

    private const string DeleteSql =
        "delete from login_ip_history where id in (select id from login_ip_history where at < @cutoff order by at limit @n)";

    private readonly NpgsqlDataSource _data = data ?? throw new ArgumentNullException(nameof(data));

    public void Ensure()
    {
        using var command = _data.CreateCommand(EnsureSql);
        command.CommandTimeout = CommandSeconds;
        command.ExecuteNonQuery();
    }

    public void Insert(IReadOnlyList<LoginIpEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            return;
        var accounts = new int[rows.Count];
        var addresses = new IPAddress[rows.Count];
        var times = new DateTime[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            accounts[index] = rows[index].AccountId;
            addresses[index] = rows[index].Address;
            times[index] = DateTime.SpecifyKind(rows[index].At, DateTimeKind.Utc);
        }
        using var command = _data.CreateCommand(InsertSql);
        command.CommandTimeout = CommandSeconds;
        command.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = accounts });
        command.Parameters.Add(new NpgsqlParameter("i", NpgsqlDbType.Array | NpgsqlDbType.Inet) { Value = addresses });
        command.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = times });
        command.ExecuteNonQuery();
    }

    public long DeleteOlderThan(DateTime cutoff, int batch, int statements)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batch, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(statements, 1);
        var limit = DateTime.SpecifyKind(cutoff, DateTimeKind.Utc);
        long total = 0;
        for (var statement = 0; statement < statements; statement++)
        {
            using var command = _data.CreateCommand(DeleteSql);
            command.CommandTimeout = CommandSeconds;
            command.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = limit });
            command.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Integer) { Value = batch });
            var deleted = command.ExecuteNonQuery();
            total += deleted;
            if (deleted < batch)
                break;
        }
        return total;
    }
}
