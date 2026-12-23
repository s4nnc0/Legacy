using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The Melee victories of <see cref="MeleeVictories"/>: one select over <c>arena_records</c> and <c>characters</c>.</summary>
public sealed partial class PostgresGameRepository
{
    internal const string MeleeVictorsSql =
        "select c.id, c.force, c.name, c.origin, c.server_id, r.victories from arena_records r join characters c on c.id = r.character_id " +
        "where r.mode = @m and r.victories > 0 order by r.victories desc, c.id limit @n";

    internal IReadOnlyList<MeleeVictor> MeleeVictors() => Read((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(MeleeVictorsSql, connection, transaction) { CommandTimeout = MeleeVictories.ReadSeconds };
        command.Parameters.AddWithValue("m", (short)MeleeVictories.Mode);
        command.Parameters.AddWithValue("n", MeleeVictories.MaximumRows);
        using var reader = command.ExecuteReader();
        var victors = new List<MeleeVictor>();
        while (reader.Read())
            victors.Add(new MeleeVictor(reader.GetInt32(0), checked((byte)reader.GetInt16(1)), reader.GetString(2), reader.GetInt16(3),
                reader.GetInt16(4), reader.GetInt32(5)));
        return (IReadOnlyList<MeleeVictor>)victors;
    });
}
