using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The answer to an 0809 page request that arrives while the connection has no room list open (no 0807 answered for its current PvP row).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<StrayRoomPagesTestingRule>))]
public enum StrayRoomPagesTestingRule
{
    /// <summary>No handler takes it: 0x0809 is not in the processor's switch, so it goes where every unknown Game request goes.</summary>
    Unanswered,

    /// <summary>A well-formed request is answered with result 0 and no rooms.</summary>
    EmptyPage,
}
