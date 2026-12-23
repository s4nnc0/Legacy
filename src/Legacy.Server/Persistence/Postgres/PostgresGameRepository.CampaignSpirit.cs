using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The Spirit of a Campaign battle in the transaction of its record (<see cref="CampaignSpiritStore"/>).</summary>
public sealed partial class PostgresGameRepository
{
    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed) =>
        RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated, flaskUpgrades,
            honor, elapsed, 0, out _);

    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit)
    {
        var recorded = RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated,
            flaskUpgrades, honor, elapsed, spirit, out var grant);
        CampaignSpiritStore.Log("PostgreSQL", characterId, battleKey, grant);
        return recorded;
    }

    /// <summary>Inside the transaction of a Campaign record, with the character's row locked: one Spirit for the character.</summary>
    private static SpiritGrant GrantSpiritIn(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, ushort item)
    {
        int types, held;
        using (var read = new NpgsqlCommand(
            "select count(*)::int, coalesce(max(quantity) filter (where item_id = @i), 0)::int from character_items where character_id = @c",
            connection, transaction))
        {
            read.Parameters.AddWithValue("c", characterId);
            read.Parameters.AddWithValue("i", (int)item);
            using var reader = read.ExecuteReader();
            reader.Read();
            (types, held) = (reader.GetInt32(0), reader.GetInt32(1));
        }
        if (CampaignSpiritStore.Refusal(item, held, types) is { } refusal)
            return new SpiritGrant(refusal, item, held);
        using (var row = new NpgsqlCommand(
            "insert into character_economy (character_id, gold, legacy_points) values (@c, @g, @p) on conflict (character_id) do nothing",
            connection, transaction))
        {
            row.Parameters.AddWithValue("c", characterId);
            row.Parameters.AddWithValue("g", CharacterEconomy.Starting.Gold);
            row.Parameters.AddWithValue("p", CharacterEconomy.Starting.LegacyPoints);
            row.ExecuteNonQuery();
        }
        using var upsert = new NpgsqlCommand(
            "insert into character_items (character_id, item_id, quantity) values (@c, @i, 1) on conflict (character_id, item_id) do update " +
            "set quantity = greatest(character_items.quantity, least(character_items.quantity + 1, @max)) returning quantity",
            connection, transaction);
        upsert.Parameters.AddWithValue("c", characterId);
        upsert.Parameters.AddWithValue("i", (int)item);
        upsert.Parameters.AddWithValue("max", SpiritCampaign.StackMaximumOf(item));
        var quantity = (int)upsert.ExecuteScalar()!;
        return new SpiritGrant(quantity > held ? SpiritGrantKind.Given : SpiritGrantKind.StackFull, item, quantity);
    }
}
