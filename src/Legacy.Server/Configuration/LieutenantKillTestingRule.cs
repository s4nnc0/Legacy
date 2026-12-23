using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What an NPC felled by a lieutenant leaves.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantKillTestingRule>))]
public enum LieutenantKillTestingRule
{
    Bare,

    /// <summary>
    /// The NPC's own drop, as a player's kill gives it (event 41 to every client, held for the corpse under dropTiming corpse); no K.O. and
    /// no heal for the master.
    /// </summary>
    Drops,
}
