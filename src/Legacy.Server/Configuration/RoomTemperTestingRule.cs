using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a PvP room row carries at wire 83..87 (<see cref="Game.ArenaWireCodec.RowTemperOffset"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomTemperTestingRule>))]
public enum RoomTemperTestingRule
{
    /// <summary>Wire 83..87 stay 0 in every row: Weapon Info shows "????" on all five stat positions.</summary>
    Off,

    Caps,
}
