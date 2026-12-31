using Legacy.Server.Domain;
using Legacy.Server.Game;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The guilds of the PostgreSQL storage (<see cref="GuildStore"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The advisory lock of every guild write.</summary>
    private const long GuildLockKey = 0x4755494C44535431;

    internal const string GuildTables = """
        create table if not exists guilds (
            id integer generated always as identity primary key,
            name text not null,
            name_key text not null unique,
            motto smallint not null,
            capacity smallint not null check (capacity between 1 and 100),
            created_at timestamptz not null
        );
        create table if not exists guild_members (
            character_id integer primary key references characters (id) on delete cascade,
            guild_id integer not null references guilds (id) on delete cascade,
            rank smallint not null check (rank between 1 and 7),
            joined_at timestamptz not null
        );
        create index if not exists guild_members_guild on guild_members (guild_id);
        create table if not exists guild_departures (
            character_id integer primary key references characters (id) on delete cascade,
            left_at timestamptz not null
        );
        """;

    private volatile bool _guildTables;

    internal IReadOnlyList<GuildRecord> Guilds() => Read((connection, transaction) =>
        GuildTablesExist(connection, transaction)
            ? ReadGuilds(connection, transaction, GuildRules.Now())
            : (IReadOnlyList<GuildRecord>)[]);

    internal bool WaitsForGuild(FriendKey key, TimeSpan wait) => Read((connection, transaction) =>
        GuildTablesExist(connection, transaction) && Waits(connection, transaction, key.CharacterId, wait, GuildRules.Now()));

    internal GuildResult CreateGuild(FriendKey master, string name, byte motto, byte capacity, int mostGuilds, TimeSpan wait) =>
        WriteGuild(master, wait, (guilds, character, waits, now) =>
            GuildLedger.Create(guilds, character, name, motto, capacity, mostGuilds, waits, now));

    internal GuildResult JoinGuild(int guildId, DateTimeOffset guildCreatedAt, FriendKey key, byte rank, TimeSpan wait) =>
        WriteGuild(key, wait, (guilds, character, waits, now) =>
            GuildLedger.Join(guilds, guildId, guildCreatedAt, character, rank, waits, now));

    internal GuildResult LeaveGuild(FriendKey key, TimeSpan wait) =>
        WriteGuild(key, wait, (guilds, character, _, _) => GuildLedger.Leave(guilds, character.Id));

    internal GuildResult DisbandGuild(FriendKey master, TimeSpan wait) =>
        WriteGuild(master, wait, (guilds, character, _, _) => GuildLedger.Disband(guilds, character.Id));

    /// <summary>The other member's character is held with the actor's, in id order, until the commit.</summary>
    internal GuildResult ChangeGuildMember(FriendKey actor, int target, GuildStep step, byte rank, TimeSpan wait) =>
        WriteGuild(actor, wait, (guilds, character, _, _) => GuildLedger.Member(guilds, character.Id, target, step, rank), target);

    private GuildResult WriteGuild(FriendKey key, TimeSpan wait,
        Func<IReadOnlyList<GuildRecord>, Character, bool, DateTimeOffset, GuildLedger.Change> decide, int? other = null)
    {
        var result = Run((connection, transaction) =>
        {
            using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
            {
                hold.Parameters.AddWithValue("key", GuildLockKey);
                hold.ExecuteNonQuery();
            }
            if (!_guildTables)
                using (var make = new NpgsqlCommand(GuildTables, connection, transaction))
                    make.ExecuteNonQuery();
            if (other is { } target)
                LockCharactersInOrder(connection, transaction, [key.CharacterId, target]);
            // Held until the commit, so a deletion of the character waits for the membership or the write sees it gone.
            if (LockCharacter(connection, transaction, key.AccountId, key.CharacterId, null, forUpdate: true) is null ||
                ReadCharacter(connection, transaction, key.AccountId, key.CharacterId, forUpdate: false) is not { } character)
                return new GuildResult(GuildOutcome.UnknownCharacter);
            var now = Microseconds(GuildRules.Now());
            var change = decide(ReadGuilds(connection, transaction, now), character,
                Waits(connection, transaction, key.CharacterId, wait, now), now);
            if (change.Outcome != GuildOutcome.Applied)
                return new GuildResult(change.Outcome);
            if (wait > TimeSpan.Zero)
                WriteDepartures(connection, transaction, [.. GuildLedger.Gone(change).Select(member => member.CharacterId)], now, wait);
            var after = ApplyGuild(connection, transaction, change);
            return new GuildResult(GuildOutcome.Applied, after?.Id ?? change.Before!.Id, after, GuildStore.NextRevision());
        });
        _guildTables = true;
        return result;
    }

    private bool GuildTablesExist(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        if (_guildTables)
            return true;
        using var command = new NpgsqlCommand("select to_regclass('guild_departures') is not null", connection, transaction);
        return _guildTables = command.ExecuteScalar() is true;
    }

    /// <summary>The guilds by id with their members, settled; a guild without a member is left out.</summary>
    private static List<GuildRecord> ReadGuilds(NpgsqlConnection connection, NpgsqlTransaction transaction, DateTimeOffset now)
    {
        var members = new Dictionary<int, List<GuildMember>>();
        using (var command = new NpgsqlCommand(
            "select m.guild_id, c.account_id, c.id, c.name, c.origin, m.rank, m.joined_at from guild_members m " +
            "join characters c on c.id = m.character_id order by m.guild_id, m.joined_at, c.id", connection, transaction))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var guild = reader.GetInt32(0);
                if (!members.TryGetValue(guild, out var list))
                    members[guild] = list = [];
                list.Add(new GuildMember(reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt16(4),
                    unchecked((byte)reader.GetInt16(5)), ReadTime(reader, 6)));
            }
        }
        var guilds = new List<GuildRecord>();
        using (var command = new NpgsqlCommand("select id, name, motto, capacity, created_at from guilds order by id", connection, transaction))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (members.TryGetValue(reader.GetInt32(0), out var list))
                    guilds.Add(new GuildRecord(reader.GetInt32(0), reader.GetString(1), unchecked((byte)reader.GetInt16(2)),
                        unchecked((byte)reader.GetInt16(3)), ReadTime(reader, 4), GuildRules.Settle(list, now)));
        }
        return guilds;
    }

    /// <summary>The guild after the change, written: its rows inserted, brought to the members it has, or deleted with it.</summary>
    private static GuildRecord? ApplyGuild(NpgsqlConnection connection, NpgsqlTransaction transaction, GuildLedger.Change change)
    {
        if (change.After is not { } after)
        {
            using var end = new NpgsqlCommand("delete from guilds where id = @g", connection, transaction);
            end.Parameters.AddWithValue("g", change.Before!.Id);
            end.ExecuteNonQuery();
            return null;
        }
        if (change.Before is null)
        {
            // Guilds whose last member was deleted: they hold a name no guild has any longer.
            using (var clear = new NpgsqlCommand(
                "delete from guilds g where not exists (select 1 from guild_members m where m.guild_id = g.id)", connection, transaction))
                clear.ExecuteNonQuery();
            using var insert = new NpgsqlCommand(
                "insert into guilds (name, name_key, motto, capacity, created_at) values (@n, @k, @m, @c, @at) returning id", connection, transaction);
            insert.Parameters.AddWithValue("n", after.Name);
            insert.Parameters.AddWithValue("k", NameKeys.Of(after.Name));
            insert.Parameters.AddWithValue("m", (short)after.Motto);
            insert.Parameters.AddWithValue("c", (short)after.Capacity);
            insert.Parameters.AddWithValue("at", after.CreatedAt);
            after = after with { Id = (int)insert.ExecuteScalar()! };
        }
        var ids = after.Members.Select(member => member.CharacterId).ToArray();
        using (var remove = new NpgsqlCommand(
            "delete from guild_members where guild_id = @g and character_id <> all(@ids)", connection, transaction))
        {
            remove.Parameters.AddWithValue("g", after.Id);
            remove.Parameters.AddWithValue("ids", ids);
            remove.ExecuteNonQuery();
        }
        using (var write = new NpgsqlCommand(
            "insert into guild_members (character_id, guild_id, rank, joined_at) " +
            "select r.id, @g, r.rank, r.joined from unnest(@ids, @ranks, @joined) as r(id, rank, joined) " +
            // A member deleted since the read is gone from characters and is left out.
            "where exists (select 1 from characters c where c.id = r.id) " +
            "on conflict (character_id) do update set rank = excluded.rank " +
            "where guild_members.guild_id = excluded.guild_id and guild_members.rank <> excluded.rank", connection, transaction))
        {
            write.Parameters.AddWithValue("g", after.Id);
            write.Parameters.AddWithValue("ids", ids);
            write.Parameters.AddWithValue("ranks", after.Members.Select(member => (short)member.Rank).ToArray());
            write.Parameters.AddWithValue("joined", after.Members.Select(member => member.JoinedAt).ToArray());
            write.ExecuteNonQuery();
        }
        return after;
    }

    private static bool Waits(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, TimeSpan wait, DateTimeOffset now)
    {
        if (wait <= TimeSpan.Zero)
            return false;
        using var command = new NpgsqlCommand("select 1 from guild_departures where character_id = @c and left_at > @since", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("since", now - wait);
        return command.ExecuteScalar() is not null;
    }

    private static void WriteDepartures(NpgsqlConnection connection, NpgsqlTransaction transaction, int[] characters, DateTimeOffset now, TimeSpan wait)
    {
        using (var clear = new NpgsqlCommand("delete from guild_departures where left_at <= @since", connection, transaction))
        {
            clear.Parameters.AddWithValue("since", now - wait);
            clear.ExecuteNonQuery();
        }
        using var write = new NpgsqlCommand(
            "insert into guild_departures (character_id, left_at) select c.id, @at from characters c where c.id = any(@ids) " +
            "on conflict (character_id) do update set left_at = excluded.left_at", connection, transaction);
        write.Parameters.AddWithValue("ids", characters);
        write.Parameters.AddWithValue("at", now);
        write.ExecuteNonQuery();
    }
}
