using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The Sharing of the friend list in the PostgreSQL storage (<see cref="FriendStore.Share"/>).</summary>
public sealed partial class PostgresGameRepository
{
    private const string FriendSharesSql =
        "select s.friend_character_id from friend_sharing s join friends f on f.character_id = s.character_id and " +
        "f.friend_character_id = s.friend_character_id join characters o on o.id = s.character_id " +
        "where o.account_id = @a and o.id = @c and not f.blocked order by s.friend_character_id";

    /// <summary>The own friend row towards the friend, held so that neither its end nor a block passes a share being written.</summary>
    private const string FriendRowSql =
        "select 1 from friends f join characters o on o.id = f.character_id " +
        "where o.account_id = @a and o.id = @c and f.friend_character_id = @f and not f.blocked";

    /// <summary>Whether the friend's own row towards the viewer stands and carries the friend's share.</summary>
    private const string FriendOpenSql =
        "select 1 from friend_sharing s join friends f on f.character_id = s.character_id and f.friend_character_id = s.friend_character_id " +
        "where s.character_id = @f and s.friend_character_id = @c and not f.blocked";

    private const string FriendAccountSql = "select account_id from characters where id = @f";

    internal IReadOnlyList<int> FriendSharesOf(FriendKey key) => Read((connection, transaction) =>
    {
        if (!CommunicationTablesExist(connection, transaction))
            return (IReadOnlyList<int>)[];
        using var command = new NpgsqlCommand(FriendSharesSql, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        using var reader = command.ExecuteReader();
        var friends = new List<int>();
        while (reader.Read())
            friends.Add(reader.GetInt32(0));
        return friends;
    });

    internal FriendSharingOutcome ShareFriends(FriendKey key, int friendCharacterId, bool open)
    {
        FriendStore.Check(key, friendCharacterId);
        var made = false;
        var outcome = Run((connection, transaction) =>
        {
            if (open)
            {
                MakeCommunicationTables(connection, transaction);
                made = true;
            }
            if (!FriendRowStands(connection, transaction, key, friendCharacterId, " for share of f"))
                return FriendSharingOutcome.NotFriends;
            if (!open)
                return DropFriendShare(connection, transaction, key.CharacterId, friendCharacterId) ? FriendSharingOutcome.Applied : FriendSharingOutcome.Unchanged;
            using var insert = new NpgsqlCommand(
                "insert into friend_sharing (character_id, friend_character_id) values (@c, @f) on conflict do nothing", connection, transaction);
            insert.Parameters.AddWithValue("c", key.CharacterId);
            insert.Parameters.AddWithValue("f", friendCharacterId);
            return insert.ExecuteNonQuery() == 0 ? FriendSharingOutcome.Unchanged : FriendSharingOutcome.Applied;
        });
        if (made)
            _communicationTables = true;
        return outcome;
    }

    internal (FriendListAccess Access, IReadOnlyList<FriendEntry> Rows) SharedFriendList(FriendKey viewer, int friendCharacterId)
    {
        FriendStore.Check(viewer, friendCharacterId);
        return Read((connection, transaction) =>
        {
            (FriendListAccess, IReadOnlyList<FriendEntry>) closed = (FriendListAccess.Closed, []);
            if (!FriendRowStands(connection, transaction, viewer, friendCharacterId, ""))
                return (FriendListAccess.NotFriends, (IReadOnlyList<FriendEntry>)[]);
            if (!CommunicationTablesExist(connection, transaction))
                return closed;
            using (var open = new NpgsqlCommand(FriendOpenSql, connection, transaction))
            {
                open.Parameters.AddWithValue("f", friendCharacterId);
                open.Parameters.AddWithValue("c", viewer.CharacterId);
                if (open.ExecuteScalar() is null)
                    return closed;
            }
            int account;
            using (var owner = new NpgsqlCommand(FriendAccountSql, connection, transaction))
            {
                owner.Parameters.AddWithValue("f", friendCharacterId);
                account = (int)owner.ExecuteScalar()!;
            }
            using var command = new NpgsqlCommand(FriendListSql, connection, transaction);
            command.Parameters.AddWithValue("a", account);
            command.Parameters.AddWithValue("c", friendCharacterId);
            using var reader = command.ExecuteReader();
            var rows = new List<FriendEntry>();
            while (reader.Read())
                rows.Add(new FriendEntry(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3), ReadTime(reader, 4)));
            return (FriendListAccess.Open, (IReadOnlyList<FriendEntry>)rows);
        });
    }

    private static bool FriendRowStands(NpgsqlConnection connection, NpgsqlTransaction transaction, FriendKey key, int friendCharacterId, string held)
    {
        using var command = new NpgsqlCommand(FriendRowSql + held, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        command.Parameters.AddWithValue("f", friendCharacterId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Removes one share; false when there was none.</summary>
    private bool DropFriendShare(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, int friendCharacterId)
    {
        if (!CommunicationTablesExist(connection, transaction))
            return false;
        using var delete = new NpgsqlCommand(
            "delete from friend_sharing where character_id = @c and friend_character_id = @f", connection, transaction);
        delete.Parameters.AddWithValue("c", characterId);
        delete.Parameters.AddWithValue("f", friendCharacterId);
        return delete.ExecuteNonQuery() != 0;
    }
}
