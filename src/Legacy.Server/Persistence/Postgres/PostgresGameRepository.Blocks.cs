using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The block list of the PostgreSQL storage (<see cref="FriendStore.Block"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The characters one blocks, oldest block first.</summary>
    internal const string BlockListSql =
        "select c.account_id, c.id, c.name, c.origin, f.created_at from friends f " +
        "join characters o on o.id = f.character_id join characters c on c.id = f.friend_character_id " +
        "where o.account_id = @a and o.id = @c and f.blocked order by f.created_at, f.friend_character_id";

    /// <summary>The characters that block one.</summary>
    internal const string BlockersSql =
        "select f.character_id from friends f join characters o on o.id = f.friend_character_id " +
        "where o.account_id = @a and o.id = @c and f.blocked order by f.character_id";

    /// <summary>A character by the key of its unique name.</summary>
    internal const string NamedCharacterSql =
        "select account_id, id, name, origin from characters where name_key = @k limit 1";

    /// <summary>The blocks of one character, counted after the lock.</summary>
    internal const string BlockCountSql =
        "select count(*) from friends where character_id = @a and blocked";

    /// <summary>The pair's row of the blocking character becomes a block (a friend row of that direction is turned into it).</summary>
    internal const string BlockUpsertSql =
        "insert into friends (character_id, friend_character_id, blocked) values (@a, @b, true) " +
        "on conflict (character_id, friend_character_id) do update set blocked = true, created_at = now()";

    /// <summary>The friend row of the other direction (the other character's own block stays).</summary>
    internal const string BlockFriendDeleteSql =
        "delete from friends where character_id = @b and friend_character_id = @a and not blocked";

    /// <summary>The block of one character on another, only that row.</summary>
    internal const string UnblockSql =
        "delete from friends where character_id = @a and friend_character_id = @b and blocked";

    internal IReadOnlyList<FriendEntry> BlocksOf(FriendKey key) => Read((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(BlockListSql, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        using var reader = command.ExecuteReader();
        var rows = new List<FriendEntry>();
        while (reader.Read())
            rows.Add(new FriendEntry(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3), ReadTime(reader, 4)));
        return (IReadOnlyList<FriendEntry>)rows;
    });

    internal IReadOnlyList<int> BlockersOf(FriendKey key) => Read((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(BlockersSql, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        using var reader = command.ExecuteReader();
        var rows = new List<int>();
        while (reader.Read())
            rows.Add(reader.GetInt32(0));
        return (IReadOnlyList<int>)rows;
    });

    internal NamedCharacter? NamedCharacter(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Read((connection, transaction) =>
        {
            using var command = new NpgsqlCommand(NamedCharacterSql, connection, transaction);
            command.Parameters.AddWithValue("k", NameKeys.Of(name));
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new NamedCharacter(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3))
                : null;
        });
    }

    internal BlockOutcome Block(FriendKey key, FriendKey target, int limit)
    {
        FriendStore.Check(key, target.CharacterId);
        return Run((connection, transaction) =>
        {
            if (!LockFriendPair(connection, transaction, key, target))
                return BlockOutcome.UnknownCharacter;
            using (var pair = new NpgsqlCommand(FriendPairSql, connection, transaction))
            {
                pair.Parameters.AddWithValue("a", key.CharacterId);
                pair.Parameters.AddWithValue("b", target.CharacterId);
                using var reader = pair.ExecuteReader();
                while (reader.Read())
                    if (reader.GetBoolean(2) && reader.GetInt32(0) == key.CharacterId)
                        return BlockOutcome.AlreadyBlocked;
            }
            using (var count = new NpgsqlCommand(BlockCountSql, connection, transaction))
            {
                count.Parameters.AddWithValue("a", key.CharacterId);
                if (Convert.ToInt64(count.ExecuteScalar()) >= limit)
                    return BlockOutcome.Full;
            }
            using (var upsert = new NpgsqlCommand(BlockUpsertSql, connection, transaction))
            {
                upsert.Parameters.AddWithValue("a", key.CharacterId);
                upsert.Parameters.AddWithValue("b", target.CharacterId);
                upsert.ExecuteNonQuery();
            }
            using (var delete = new NpgsqlCommand(BlockFriendDeleteSql, connection, transaction))
            {
                delete.Parameters.AddWithValue("a", key.CharacterId);
                delete.Parameters.AddWithValue("b", target.CharacterId);
                delete.ExecuteNonQuery();
            }
            return BlockOutcome.Applied;
        });
    }

    internal BlockOutcome Unblock(FriendKey key, int blockedCharacterId)
    {
        FriendStore.Check(key, blockedCharacterId);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, key.AccountId, key.CharacterId, null, forUpdate: false) is null)
                return BlockOutcome.UnknownCharacter;
            using var delete = new NpgsqlCommand(UnblockSql, connection, transaction);
            delete.Parameters.AddWithValue("a", key.CharacterId);
            delete.Parameters.AddWithValue("b", blockedCharacterId);
            return delete.ExecuteNonQuery() == 0 ? BlockOutcome.NotBlocked : BlockOutcome.Applied;
        });
    }
}
