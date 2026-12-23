using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How much a Battle connection's push queue may hold (<see cref="Battle.ArenaBattleChannel"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleOutboxTestingRule>))]
public enum BattleOutboxTestingRule
{
    Unbounded,

    /// <summary>
    /// At most <see cref="Battle.ArenaBattleChannel.OutboxLimit"/> batches wait; a push that finds the queue full closes that Battle
    /// connection alone (its seat becomes a COM where disconnects stand) and the other seats go on.
    /// </summary>
    Bounded,
}
