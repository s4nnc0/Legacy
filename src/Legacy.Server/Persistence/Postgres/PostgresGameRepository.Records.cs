using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>War Records: Arena/Confront records and receipts, and Campaign records.</summary>
public sealed partial class PostgresGameRepository : IArenaRecordRepository, IArenaHistoryRepository, ICampaignRecordRepository
{
    private const string ArenaRecordColumns =
        "matches, victories, defeats, draws, knockouts, withdrawals, honor, play_seconds, total_knockouts, occupied, upgrades";

    public ArenaRecord? GetArenaRecord(int accountId, int characterId, byte mode = 16) => Read((connection, transaction) =>
    {
        var createdAt = LockCharacter(connection, transaction, accountId, characterId, null, forUpdate: false);
        return createdAt is null ? null : ReadArenaRecord(connection, transaction, accountId, characterId, createdAt.Value, mode);
    });

    public bool HasArenaReceipt(Guid matchId) => Run((connection, transaction) =>
    {
        using var command = new NpgsqlCommand("select 1 from arena_receipts where match_id = @m", connection, transaction);
        command.Parameters.AddWithValue("m", matchId);
        return command.ExecuteScalar() is not null;
    });

    public bool RecordArenaMatch(ArenaMatchReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.MatchId == Guid.Empty || receipt.Participants.Count == 0 ||
            receipt.Participants.Select(item => item.CharacterId).Distinct().Count() != receipt.Participants.Count)
            throw new ArgumentException("An Arena receipt needs an id and distinct participants.", nameof(receipt));
        return Run((connection, transaction) =>
        {
            LockCharactersInOrder(connection, transaction, receipt.Participants.Select(item => item.CharacterId));
            return RecordArenaMatchIn(connection, transaction, receipt);
        });
    }

    /// <summary>Inside a transaction that holds the participants' rows (<see cref="LockCharactersInOrder"/>).</summary>
    private static bool RecordArenaMatchIn(NpgsqlConnection connection, NpgsqlTransaction transaction, ArenaMatchReceipt receipt,
        ResultDeadline? due = null)
    {
        using (var insert = new NpgsqlCommand(
            "insert into arena_receipts (match_id, mode, finished_at, elapsed_seconds, code, first_team_knockouts, " +
            "second_team_knockouts) values (@m, @mode, @at, @e, @code, @k1, @k2) on conflict (match_id) do nothing " +
            "returning match_id", connection, transaction))
        {
            var p = insert.Parameters;
            p.AddWithValue("m", receipt.MatchId);
            p.AddWithValue("mode", (short)receipt.Mode);
            p.AddWithValue("at", Microseconds(receipt.FinishedAt));
            p.AddWithValue("e", receipt.ElapsedSeconds);
            p.AddWithValue("code", (short)receipt.Code);
            p.AddWithValue("k1", receipt.FirstTeamKnockouts);
            p.AddWithValue("k2", receipt.SecondTeamKnockouts);
            if (insert.ExecuteScalar() is null)
                return false;
        }
        for (var position = 0; position < receipt.Participants.Count; position++)
        {
            due?.Check();
            WriteParticipant(connection, transaction, receipt.MatchId, position, receipt.Participants[position]);
        }

        foreach (var participant in receipt.Participants)
        {
            due?.Check();
            if (LockCharacter(connection, transaction, participant.AccountId, participant.CharacterId, null,
                    forUpdate: true) is null)
                continue;
            using var upsert = new NpgsqlCommand(
                $"insert into arena_records (character_id, mode, {ArenaRecordColumns}) values (@c, @mode, 1, @v, @d, " +
                "@dr, @k, @w, @h, @s, @tk, @o, @u) on conflict (character_id, mode) do update set " +
                "matches = arena_records.matches + 1, victories = arena_records.victories + @v, " +
                "defeats = arena_records.defeats + @d, draws = arena_records.draws + @dr, " +
                "knockouts = arena_records.knockouts + @k, withdrawals = arena_records.withdrawals + @w, " +
                "honor = arena_records.honor + @h, play_seconds = arena_records.play_seconds + @s, " +
                "total_knockouts = arena_records.total_knockouts + @tk, occupied = arena_records.occupied + @o, " +
                "upgrades = arena_records.upgrades + @u", connection, transaction);
            var p = upsert.Parameters;
            p.AddWithValue("c", participant.CharacterId);
            p.AddWithValue("mode", (short)receipt.Mode);
            p.AddWithValue("v", participant.Victory ? 1 : 0);
            p.AddWithValue("d", participant.Defeat ? 1 : 0);
            p.AddWithValue("dr", !participant.Victory && !participant.Defeat ? 1 : 0);
            p.AddWithValue("k", participant.Knockouts);
            p.AddWithValue("w", participant.Withdrawals);
            p.AddWithValue("h", participant.Honor);
            p.AddWithValue("s", Math.Max(0, receipt.ElapsedSeconds));
            p.AddWithValue("tk", participant.TotalKnockouts ?? 0);
            p.AddWithValue("o", participant.Occupied ?? 0);
            p.AddWithValue("u", participant.Upgrades ?? 0);
            upsert.ExecuteNonQuery();
        }
        due?.Check();
        PruneReceipts(connection, transaction, receipt.Participants.Select(item => item.CharacterId).ToArray());
        return true;
    }

    public IReadOnlyList<ArenaMatchReceipt> GetRecentArenaReceipts(int accountId, int characterId,
        IReadOnlyCollection<byte> modes, int count)
    {
        ArgumentNullException.ThrowIfNull(modes);
        if (count <= 0 || modes.Count == 0)
            return [];
        return Read((connection, transaction) =>
        {
            var createdAt = LockCharacter(connection, transaction, accountId, characterId, null, forUpdate: false);
            if (createdAt is null)
                return (IReadOnlyList<ArenaMatchReceipt>)[];
            var ids = new List<Guid>();
            using (var command = new NpgsqlCommand(
                "select r.match_id from arena_receipts r where r.mode = any(@modes) and r.finished_at >= @created and " +
                "exists (select 1 from arena_receipt_participants p where p.match_id = r.match_id and " +
                "p.account_id = @a and p.character_id = @c) order by r.finished_at desc limit @n", connection, transaction))
            {
                command.Parameters.AddWithValue("modes", modes.Select(mode => (short)mode).ToArray());
                command.Parameters.AddWithValue("created", createdAt.Value);
                command.Parameters.AddWithValue("a", accountId);
                command.Parameters.AddWithValue("c", characterId);
                command.Parameters.AddWithValue("n", count);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    ids.Add(reader.GetGuid(0));
            }
            return ReadReceipts(connection, transaction, ids);
        });
    }

    public CampaignRecord? GetCampaignRecord(int accountId, int characterId) => Read((connection, transaction) =>
    {
        var createdAt = LockCharacter(connection, transaction, accountId, characterId, null, forUpdate: false);
        return createdAt is null ? null : ReadCampaignRecord(connection, transaction, accountId, characterId, createdAt.Value);
    });

    private bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit, out SpiritGrant? grant)
    {
        SpiritGrant? given = null;
        var recorded = Run((connection, transaction) =>
        {
            given = null;
            var createdAt = LockCharacter(connection, transaction, accountId, characterId, null, forUpdate: true);
            if (createdAt is null)
                return false;
            var current = ReadCampaignRecord(connection, transaction, accountId, characterId, createdAt.Value);
            if (current is not null && current.LastBattleKey == battleKey && LastBattleProcess(connection, transaction, characterId) == ProcessId)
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
            p.AddWithValue("c", characterId);
            p.AddWithValue("v", victory ? 1 : 0);
            p.AddWithValue("d", defeat ? 1 : 0);
            p.AddWithValue("k", knockouts);
            p.AddWithValue("b", basesCaptured);
            p.AddWithValue("o", officersDefeated);
            p.AddWithValue("f", flaskUpgrades);
            p.AddWithValue("h", honor);
            p.AddWithValue("s", (int)Math.Max(0, elapsed.TotalSeconds));
            p.AddWithValue("key", battleKey);
            p.AddWithValue("process", ProcessId);
            upsert.ExecuteNonQuery();
            // testing.spirits campaign: the Spirit in the same transaction (PostgresGameRepository.CampaignSpirit.cs).
            if (spirit != 0) given = GrantSpiritIn(connection, transaction, characterId, spirit);
            return true;
        });
        grant = given;
        return recorded;
    }

    /// <summary>This server process; Campaign battle keys are unique only within one.</summary>
    internal static readonly Guid ProcessId = Guid.NewGuid();

    private static Guid? LastBattleProcess(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        using var command = new NpgsqlCommand(
            "select last_battle_process from campaign_records where character_id = @c", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is Guid process ? process : null;
    }

    private static ArenaRecord? ReadArenaRecord(NpgsqlConnection connection, NpgsqlTransaction transaction, int accountId,
        int characterId, DateTimeOffset createdAt, byte mode)
    {
        using var command = new NpgsqlCommand(
            $"select {ArenaRecordColumns} from arena_records where character_id = @c and mode = @mode", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("mode", (short)mode);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new ArenaRecord(accountId, characterId, createdAt, mode, reader.GetInt32(0), reader.GetInt32(1),
            reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6),
            reader.GetInt32(7))
        {
            TotalKnockouts = reader.GetInt32(8),
            Occupied = reader.GetInt32(9),
            Upgrades = reader.GetInt32(10),
        };
    }

    private static CampaignRecord? ReadCampaignRecord(NpgsqlConnection connection, NpgsqlTransaction transaction,
        int accountId, int characterId, DateTimeOffset createdAt)
    {
        using var command = new NpgsqlCommand(
            "select sorties, victories, defeats, knockouts, bases_captured, officers_defeated, flask_upgrades, honor, " +
            "play_seconds, last_battle_key from campaign_records where character_id = @c", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new CampaignRecord(accountId, characterId, createdAt, reader.GetInt32(0), reader.GetInt32(1),
                reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6),
                reader.GetInt32(7), reader.GetInt32(8), reader.GetInt64(9))
            : null;
    }

    private static void WriteParticipant(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid matchId,
        int position, ArenaMatchParticipant participant)
    {
        using var command = new NpgsqlCommand(
            "insert into arena_receipt_participants (match_id, position, account_id, character_id, team, victory, " +
            "defeat, knockouts, withdrawals, honor, total_knockouts, occupied, upgrades) values (@m, @pos, @a, @c, @t, " +
            "@v, @d, @k, @w, @h, @tk, @o, @u)", connection, transaction);
        var p = command.Parameters;
        p.AddWithValue("m", matchId);
        p.AddWithValue("pos", (short)position);
        p.AddWithValue("a", participant.AccountId);
        p.AddWithValue("c", participant.CharacterId);
        p.AddWithValue("t", participant.Team);
        p.AddWithValue("v", participant.Victory);
        p.AddWithValue("d", participant.Defeat);
        p.AddWithValue("k", participant.Knockouts);
        p.AddWithValue("w", participant.Withdrawals);
        p.AddWithValue("h", participant.Honor);
        p.AddWithValue("tk", (object?)participant.TotalKnockouts ?? DBNull.Value);
        p.AddWithValue("o", (object?)participant.Occupied ?? DBNull.Value);
        p.AddWithValue("u", (object?)participant.Upgrades ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Receipts with their participants, in the order of <paramref name="ids"/>.</summary>
    private static List<ArenaMatchReceipt> ReadReceipts(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<Guid> ids)
    {
        if (ids.Count == 0)
            return [];
        var participants = ids.ToDictionary(id => id, _ => new List<ArenaMatchParticipant>());
        using (var command = new NpgsqlCommand(
            "select match_id, account_id, character_id, team, victory, defeat, knockouts, withdrawals, honor, " +
            "total_knockouts, occupied, upgrades from arena_receipt_participants where match_id = any(@ids) " +
            "order by match_id, position", connection, transaction))
        {
            command.Parameters.AddWithValue("ids", ids.ToArray());
            using var reader = command.ExecuteReader();
            while (reader.Read())
                participants[reader.GetGuid(0)].Add(new ArenaMatchParticipant(reader.GetInt32(1), reader.GetInt32(2),
                    reader.GetInt32(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetInt32(6), reader.GetInt32(7),
                    reader.GetInt32(8))
                {
                    TotalKnockouts = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                    Occupied = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                    Upgrades = reader.IsDBNull(11) ? null : reader.GetInt32(11),
                });
        }
        var receipts = new Dictionary<Guid, ArenaMatchReceipt>();
        using (var command = new NpgsqlCommand(
            "select match_id, mode, finished_at, elapsed_seconds, code, first_team_knockouts, second_team_knockouts " +
            "from arena_receipts where match_id = any(@ids)", connection, transaction))
        {
            command.Parameters.AddWithValue("ids", ids.ToArray());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetGuid(0);
                receipts[id] = new ArenaMatchReceipt(id, checked((byte)reader.GetInt16(1)), ReadTime(reader, 2),
                    reader.GetInt32(3), checked((byte)reader.GetInt16(4)), reader.GetInt32(5), reader.GetInt32(6),
                    Array.AsReadOnly(participants[id].ToArray()));
            }
        }
        return ids.Where(receipts.ContainsKey).Select(id => receipts[id]).ToList();
    }

    /// <summary>
    /// Drops every receipt of these characters that is no longer among the newest <see cref="JsonGameRepository.ReceiptsKeptPerCharacter"/>
    /// of any of its participants.
    /// </summary>
    private static void PruneReceipts(NpgsqlConnection connection, NpgsqlTransaction transaction, int[] characterIds)
    {
        // Only receipts of these characters can fall out; each is ranked among all receipts of each of its participants.
        using var command = new NpgsqlCommand(
            "with candidates as (select distinct match_id from arena_receipt_participants where character_id = any(@ids)), " +
            "people as (select distinct account_id, character_id from arena_receipt_participants where match_id in " +
            "(select match_id from candidates)), ranked as (select p.match_id, row_number() over (partition by " +
            "p.account_id, p.character_id order by r.finished_at desc) as n from arena_receipt_participants p join " +
            "arena_receipts r on r.match_id = p.match_id where (p.account_id, p.character_id) in (select account_id, " +
            "character_id from people)), kept as (select distinct match_id from ranked where n <= @keep) " +
            "delete from arena_receipts where match_id in (select match_id from candidates) and match_id not in " +
            "(select match_id from kept)", connection, transaction);
        command.Parameters.AddWithValue("ids", characterIds);
        command.Parameters.AddWithValue("keep", JsonGameRepository.ReceiptsKeptPerCharacter);
        command.ExecuteNonQuery();
    }
}
