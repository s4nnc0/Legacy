using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository
{
    /// <summary>The friends of a character (not its blocks), oldest friendship first.</summary>
    internal const string FriendListSql =
        "select c.account_id, c.id, c.name, c.origin, f.created_at from friends f " +
        "join characters o on o.id = f.character_id join characters c on c.id = f.friend_character_id " +
        "where o.account_id = @a and o.id = @c and not f.blocked order by f.created_at, f.friend_character_id";

    /// <summary>Both characters of a pair, locked in the order of their ids (two requests on one pair wait for each other).</summary>
    internal const string FriendLockSql =
        "select id, account_id from characters where id = any(@ids) order by id for update";

    /// <summary>The rows between the two characters and the friend count of each, read after the lock.</summary>
    internal const string FriendPairSql =
        "select character_id, friend_character_id, blocked from friends " +
        "where character_id = @a and friend_character_id = @b or character_id = @b and friend_character_id = @a";

    internal const string FriendCountSql =
        "select count(*) filter (where character_id = @a), count(*) filter (where character_id = @b) from friends " +
        "where character_id in (@a, @b) and not blocked";

    /// <summary>The two rows of a friendship.</summary>
    internal const string FriendInsertSql =
        "insert into friends (character_id, friend_character_id, blocked) values (@a, @b, false), (@b, @a, false) " +
        "on conflict (character_id, friend_character_id) do nothing";

    /// <summary>Both rows of a friendship (a block, with <c>blocked</c>, is not one).</summary>
    internal const string FriendDeleteSql =
        "delete from friends where not blocked and " +
        "(character_id = @a and friend_character_id = @b or character_id = @b and friend_character_id = @a)";

    internal IReadOnlyList<FriendEntry> FriendsOf(FriendKey key) => Read((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(FriendListSql, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        using var reader = command.ExecuteReader();
        var rows = new List<FriendEntry>();
        while (reader.Read())
            rows.Add(new FriendEntry(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3), ReadTime(reader, 4)));
        return (IReadOnlyList<FriendEntry>)rows;
    });

    internal FriendOutcome Befriend(FriendKey asker, FriendKey target, int limit)
    {
        FriendStore.Check(asker, target.CharacterId);
        return Run((connection, transaction) =>
        {
            if (!LockFriendPair(connection, transaction, asker, target))
                return FriendOutcome.UnknownCharacter;
            bool ab = false, ba = false;
            using (var pair = new NpgsqlCommand(FriendPairSql, connection, transaction))
            {
                pair.Parameters.AddWithValue("a", asker.CharacterId);
                pair.Parameters.AddWithValue("b", target.CharacterId);
                using var reader = pair.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.GetBoolean(2))
                        return FriendOutcome.Blocked;
                    if (reader.GetInt32(0) == asker.CharacterId) ab = true; else ba = true;
                }
            }
            if (ab && ba)
                return FriendOutcome.AlreadyFriends;
            long askerCount, targetCount;
            using (var count = new NpgsqlCommand(FriendCountSql, connection, transaction))
            {
                count.Parameters.AddWithValue("a", asker.CharacterId);
                count.Parameters.AddWithValue("b", target.CharacterId);
                using var reader = count.ExecuteReader();
                reader.Read();
                (askerCount, targetCount) = (reader.GetInt64(0), reader.GetInt64(1));
            }
            if (!ab && askerCount >= limit)
                return FriendOutcome.AskerFull;
            if (!ba && targetCount >= limit)
                return FriendOutcome.TargetFull;
            using (var insert = new NpgsqlCommand(FriendInsertSql, connection, transaction))
            {
                insert.Parameters.AddWithValue("a", asker.CharacterId);
                insert.Parameters.AddWithValue("b", target.CharacterId);
                insert.ExecuteNonQuery();
            }
            return FriendOutcome.Applied;
        });
    }

    internal FriendOutcome Unfriend(FriendKey key, int friendCharacterId)
    {
        FriendStore.Check(key, friendCharacterId);
        return Run((connection, transaction) =>
        {
            if (LockCharacter(connection, transaction, key.AccountId, key.CharacterId, null, forUpdate: false) is null)
                return FriendOutcome.UnknownCharacter;
            using var delete = new NpgsqlCommand(FriendDeleteSql, connection, transaction);
            delete.Parameters.AddWithValue("a", key.CharacterId);
            delete.Parameters.AddWithValue("b", friendCharacterId);
            return delete.ExecuteNonQuery() == 0 ? FriendOutcome.NotFriends : FriendOutcome.Applied;
        });
    }

    /// <summary>Locks both characters in id order; false when either is not stored under its account.</summary>
    private static bool LockFriendPair(NpgsqlConnection connection, NpgsqlTransaction transaction, FriendKey asker, FriendKey target)
    {
        using var command = new NpgsqlCommand(FriendLockSql, connection, transaction);
        command.Parameters.AddWithValue("ids", new[] { asker.CharacterId, target.CharacterId });
        using var reader = command.ExecuteReader();
        var found = 0;
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            var account = reader.GetInt32(1);
            if (id == asker.CharacterId && account == asker.AccountId || id == target.CharacterId && account == target.AccountId)
                found++;
        }
        return found == 2;
    }
}
