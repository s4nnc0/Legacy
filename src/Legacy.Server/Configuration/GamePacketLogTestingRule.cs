using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<GamePacketLogTestingRule>))]
public enum GamePacketLogTestingRule
{
    /// <summary>One line for every Game packet.</summary>
    All,

    /// <summary>
    /// No line for 01:01 (heartbeat), 03:0C and 03:0D (walking), 03:0F, 03:10, 03:11 and 03:30 (a body's records) and 08:09 (a room list
    /// page).
    /// </summary>
    Quiet,
}
