using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What an Arena/Melee/Mock room does when a member leaves it without its own 080D.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomLeaveTestingRule>))]
public enum RoomLeaveTestingRule
{
    /// <summary>The member is dropped only when the room is next read (a page, a join, the launch) and nobody is told.</summary>
    Prune,

    Push,
}
