using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The database's side of the battle-result journal (<see cref="IResultJournalStorage"/>).</summary>
public sealed partial class PostgresGameRepository : IResultJournalStorage
{
    /// <summary>The advisory lock the side tables are made under ("LEGACY"), not the migrations' one.</summary>
    private const long JournalTablesLockKey = 0x4C4743594A524E4C;

    private const string JournalTables = """
        create table if not exists applied_results (
            result_id uuid primary key,
            kind smallint not null,
            applied_at timestamptz not null
        );
        create index if not exists applied_results_applied_at on applied_results (applied_at);
        create table if not exists storage_identity (
            one boolean primary key default true check (one),
            id uuid not null,
            created_at timestamptz not null
        );
        """;

    private volatile bool _keyed;

    string IResultJournalStorage.JournalName
    {
        get
        {
            var schema = new NpgsqlConnectionStringBuilder(_connectionString).SearchPath;
            return string.IsNullOrWhiteSpace(schema) ? Place : $"{Place} (schema {schema})";
        }
    }

    bool IResultJournalStorage.KeyedResults
    {
        get => _keyed;
        set => _keyed = value;
    }

    Guid? IResultJournalStorage.JournalIdentity(bool create) => create
        ? Run<Guid?>((connection, transaction) =>
        {
            using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
            {
                hold.Parameters.AddWithValue("key", JournalTablesLockKey);
                hold.ExecuteNonQuery();
            }
            using (var make = new NpgsqlCommand(JournalTables, connection, transaction))
                make.ExecuteNonQuery();
            using (var insert = new NpgsqlCommand(
                "insert into storage_identity (one, id, created_at) values (true, @id, now()) on conflict (one) do nothing",
                connection, transaction))
            {
                insert.Parameters.AddWithValue("id", Guid.NewGuid());
                insert.ExecuteNonQuery();
            }
            using var read = new NpgsqlCommand("select id from storage_identity", connection, transaction);
            return (Guid)read.ExecuteScalar()!;
        })
        : Read<Guid?>((connection, transaction) =>
        {
            using (var exists = new NpgsqlCommand(
                "select to_regclass('storage_identity') is not null and to_regclass('applied_results') is not null",
                connection, transaction))
                if (exists.ExecuteScalar() is not true)
                    return null;
            using var read = new NpgsqlCommand("select id from storage_identity", connection, transaction);
            return read.ExecuteScalar() is Guid identity ? identity : null;
        });

    int IResultJournalStorage.PruneAppliedResults(TimeSpan keep) => Run((connection, transaction) =>
    {
        using var prune = new NpgsqlCommand("delete from applied_results where applied_at < @cut", connection, transaction);
        prune.Parameters.AddWithValue("cut", Microseconds(DateTimeOffset.UtcNow - keep));
        return prune.ExecuteNonQuery();
    });

    /// <summary>The prune of the keys while the server runs (the result writer's replay thread, once a day).</summary>
    internal int PruneAppliedResultsBriefly(TimeSpan keep)
    {
        var outer = t_results;
        t_results = true;
        try
        {
            return Run((connection, transaction) =>
            {
                using (var limits = new NpgsqlCommand($"set local lock_timeout = '{ResultLockWait}'; " +
                           $"set local statement_timeout = '{ResultStatementLimit}'", connection, transaction))
                    limits.ExecuteNonQuery();
                using var prune = new NpgsqlCommand("delete from applied_results where applied_at < @cut", connection, transaction);
                prune.Parameters.AddWithValue("cut", Microseconds(DateTimeOffset.UtcNow - keep));
                return prune.ExecuteNonQuery();
            });
        }
        finally
        {
            t_results = outer;
        }
    }

    /// <summary>The first statement of a keyed result after the row locks: false when its key is kept already.</summary>
    private static bool KeepResultKey(NpgsqlConnection connection, NpgsqlTransaction transaction, BattleResult result)
    {
        using var insert = new NpgsqlCommand(
            "insert into applied_results (result_id, kind, applied_at) values (@id, @kind, now()) on conflict (result_id) " +
            "do nothing returning result_id", connection, transaction);
        insert.Parameters.AddWithValue("id", result.ResultId);
        insert.Parameters.AddWithValue("kind", (short)result.Kind);
        return insert.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Inside a keyed result's transaction, after its key: one Campaign battle on the character's record, with the entry's battle key and
    /// process.
    /// </summary>
    private static bool RecordCampaignIn(NpgsqlConnection connection, NpgsqlTransaction transaction, CampaignBattleEntry entry,
        out SpiritGrant? spirit)
    {
        spirit = null;
        if (LockCharacter(connection, transaction, entry.AccountId, entry.CharacterId, null, forUpdate: true) is null)
            return false;
        using var upsert = new NpgsqlCommand(
            "insert into campaign_records (character_id, sorties, victories, defeats, knockouts, bases_captured, " +
            "officers_defeated, flask_upgrades, honor, play_seconds, last_battle_key, last_battle_process) values (@c, 1, " +
            "@v, @d, @k, @b, @o, @f, @h, @s, @key, @process) on conflict (character_id) do update set sorties = campaign_records.sorties + 1, " +
            "victories = campaign_records.victories + @v, defeats = campaign_records.defeats + @d, " +
            "knockouts = campaign_records.knockouts + @k, bases_captured = campaign_records.bases_captured + @b, " +
            "officers_defeated = campaign_records.officers_defeated + @o, " +
            "flask_upgrades = campaign_records.flask_upgrades + @f, honor = campaign_records.honor + @h, " +
            "play_seconds = campaign_records.play_seconds + @s, last_battle_key = @key, last_battle_process = @process",
            connection, transaction);
        var p = upsert.Parameters;
        p.AddWithValue("c", entry.CharacterId);
        p.AddWithValue("v", entry.Victory ? 1 : 0);
        p.AddWithValue("d", entry.Defeat ? 1 : 0);
        p.AddWithValue("k", entry.Knockouts);
        p.AddWithValue("b", entry.BasesCaptured);
        p.AddWithValue("o", entry.OfficersDefeated);
        p.AddWithValue("f", entry.FlaskUpgrades);
        p.AddWithValue("h", entry.Honor);
        p.AddWithValue("s", (int)Math.Max(0, entry.Elapsed.TotalSeconds));
        p.AddWithValue("key", entry.BattleKey);
        p.AddWithValue("process", entry.ProcessId);
        upsert.ExecuteNonQuery();
        // testing.spirits campaign: the Spirit under the same key, in the same transaction (PostgresGameRepository.CampaignSpirit.cs).
        if (entry.Spirit != 0) spirit = GrantSpiritIn(connection, transaction, entry.CharacterId, entry.Spirit);
        return true;
    }

    internal Guid? LastCampaignProcess(int characterId) => Read((connection, transaction) =>
        LastBattleProcess(connection, transaction, characterId));
}
