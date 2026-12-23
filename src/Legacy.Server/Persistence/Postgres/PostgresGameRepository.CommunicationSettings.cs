using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The Communication Settings of the PostgreSQL storage (<see cref="CommunicationSettingsStore"/>).</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The advisory lock both side tables are made under ("COMMMENU").</summary>
    private const long CommunicationTablesLockKey = 0x434F4D4D4D454E55;

    private const string CommunicationTables = """
        create table if not exists communication_settings (
            character_id integer primary key references characters (id) on delete cascade,
            flags smallint not null,
            contact smallint not null,
            time_zone smallint not null,
            weapon integer not null,
            self_introduction text not null,
            invite_message text not null,
            friend_message text not null
        );
        create table if not exists friend_sharing (
            character_id integer not null,
            friend_character_id integer not null,
            primary key (character_id, friend_character_id),
            foreign key (character_id, friend_character_id) references friends (character_id, friend_character_id) on delete cascade
        );
        """;

    private const string CommunicationSettingsSql =
        "select s.flags, s.contact, s.time_zone, s.weapon, s.self_introduction, s.invite_message, s.friend_message " +
        "from communication_settings s join characters c on c.id = s.character_id where c.account_id = @a and c.id = @c";

    private const string CommunicationSettingsUpsertSql =
        "insert into communication_settings (character_id, flags, contact, time_zone, weapon, self_introduction, invite_message, friend_message) " +
        "values (@c, @flags, @contact, @zone, @weapon, @intro, @invite, @friend) on conflict (character_id) do update set " +
        "flags = excluded.flags, contact = excluded.contact, time_zone = excluded.time_zone, weapon = excluded.weapon, " +
        "self_introduction = excluded.self_introduction, invite_message = excluded.invite_message, friend_message = excluded.friend_message";

    private volatile bool _communicationTables;

    internal CommunicationValues? CommunicationSettingsOf(FriendKey key) => Read((connection, transaction) =>
        CommunicationTablesExist(connection, transaction) ? ReadCommunicationSettings(connection, transaction, key) : null);

    internal CommunicationSettingsOutcome SaveCommunicationSettings(FriendKey key, CommunicationValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var outcome = Run((connection, transaction) =>
        {
            // The tables first: their creation locks characters and friends, which no row lock of this transaction may precede.
            MakeCommunicationTables(connection, transaction);
            if (LockCharacter(connection, transaction, key.AccountId, key.CharacterId, null, forUpdate: false) is null)
                return CommunicationSettingsOutcome.UnknownCharacter;
            if ((ReadCommunicationSettings(connection, transaction, key) ?? CommunicationValues.Default) == values)
                return CommunicationSettingsOutcome.Unchanged;
            using var command = new NpgsqlCommand(CommunicationSettingsUpsertSql, connection, transaction);
            command.Parameters.AddWithValue("c", key.CharacterId);
            command.Parameters.AddWithValue("flags", (short)values.Flags);
            command.Parameters.AddWithValue("contact", (short)values.Contact);
            command.Parameters.AddWithValue("zone", (short)values.TimeZone);
            command.Parameters.AddWithValue("weapon", (int)values.Weapon);
            command.Parameters.AddWithValue("intro", values.SelfIntroduction);
            command.Parameters.AddWithValue("invite", values.InviteMessage);
            command.Parameters.AddWithValue("friend", values.FriendMessage);
            command.ExecuteNonQuery();
            return CommunicationSettingsOutcome.Applied;
        });
        // Only after the commit: a transaction that failed made no table.
        _communicationTables = true;
        return outcome;
    }

    /// <summary>Makes both side tables in this transaction, once per storage object that has not seen them.</summary>
    private void MakeCommunicationTables(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        if (CommunicationTablesExist(connection, transaction))
            return;
        using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
        {
            hold.Parameters.AddWithValue("key", CommunicationTablesLockKey);
            hold.ExecuteNonQuery();
        }
        using var make = new NpgsqlCommand(CommunicationTables, connection, transaction);
        make.ExecuteNonQuery();
    }

    private bool CommunicationTablesExist(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        if (_communicationTables)
            return true;
        using var command = new NpgsqlCommand(
            "select to_regclass('communication_settings') is not null and to_regclass('friend_sharing') is not null", connection, transaction);
        if (command.ExecuteScalar() is not true)
            return false;
        _communicationTables = true;
        return true;
    }

    /// <summary>
    /// The row as the client may hold it (<see cref="CommunicationValues.Checked"/>): a value past a byte reads as one out of range.
    /// </summary>
    private static CommunicationValues? ReadCommunicationSettings(NpgsqlConnection connection, NpgsqlTransaction transaction, FriendKey key)
    {
        using var command = new NpgsqlCommand(CommunicationSettingsSql, connection, transaction);
        command.Parameters.AddWithValue("a", key.AccountId);
        command.Parameters.AddWithValue("c", key.CharacterId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        static byte Small(short value) => value is >= 0 and < byte.MaxValue ? (byte)value : byte.MaxValue;
        return new CommunicationValues((byte)(reader.GetInt16(0) & byte.MaxValue), Small(reader.GetInt16(1)), Small(reader.GetInt16(2)),
            reader.GetInt32(3) is >= 0 and <= ushort.MaxValue and var weapon ? (ushort)weapon : (ushort)0,
            reader.GetString(4), reader.GetString(5), reader.GetString(6)).Checked();
    }
}
