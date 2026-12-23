using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Whether a PvP battle on a field map takes a random authored layout of its map (<see cref="Game.BattleLayoutRandomizer"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RandomBattleLayoutsTestingRule>))]
public enum RandomBattleLayoutsTestingRule
{
    /// <summary>Every battle takes its map's fixed variant.</summary>
    Off,

    /// <summary>One uniform draw per match from the eligible variants and the map's own; the map's own when the data is missing.</summary>
    On,
}
