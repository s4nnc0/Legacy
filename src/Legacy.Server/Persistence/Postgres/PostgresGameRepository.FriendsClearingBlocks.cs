using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository
{
    /// <summary>The block rows of a pair, either direction (a friend row of the pair is not one).</summary>
    internal const string FriendBlockClearSql =
        "delete from friends where blocked and " +
        "(character_id = @a and friend_character_id = @b or character_id = @b and friend_character_id = @a)";

    internal (FriendOutcome Outcome, int Cleared) BefriendClearingBlocks(FriendKey asker, FriendKey target, int limit)
    {
        FriendStore.Check(asker, target.CharacterId);
        return Run((connection, transaction) =>
        {
            if (!LockFriendPair(connection, transaction, asker, target))
                return (FriendOutcome.UnknownCharacter, 0);
            bool ab = false, ba = false, blocked = false;
            using (var pair = new NpgsqlCommand(FriendPairSql, connection, transaction))
            {
                pair.Parameters.AddWithValue("a", asker.CharacterId);
                pair.Parameters.AddWithValue("b", target.CharacterId);
                using var reader = pair.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.GetBoolean(2))
                        blocked = true;
                    else if (reader.GetInt32(0) == asker.CharacterId)
                        ab = true;
                    else
                        ba = true;
                }
            }
            if (ab && ba)
                return (FriendOutcome.AlreadyFriends, 0);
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
                return (FriendOutcome.AskerFull, 0);
            if (!ba && targetCount >= limit)
                return (FriendOutcome.TargetFull, 0);
            var cleared = 0;
            if (blocked)
            {
                using var clear = new NpgsqlCommand(FriendBlockClearSql, connection, transaction);
                clear.Parameters.AddWithValue("a", asker.CharacterId);
                clear.Parameters.AddWithValue("b", target.CharacterId);
                cleared = clear.ExecuteNonQuery();
            }
            using (var insert = new NpgsqlCommand(FriendInsertSql, connection, transaction))
            {
                insert.Parameters.AddWithValue("a", asker.CharacterId);
                insert.Parameters.AddWithValue("b", target.CharacterId);
                insert.ExecuteNonQuery();
            }
            return (FriendOutcome.Applied, cleared);
        });
    }
}
