using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What goes before a streamed NPC group's event 29 in a Confront.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcSlotTestingRule>))]
public enum NpcSlotTestingRule
{
    /// <summary>Event 29 alone: the server's own account of which roles the client holds.</summary>
    Trust,

    /// <summary>Event 33 for every role of the group first, in one packet.</summary>
    Clear,
}
