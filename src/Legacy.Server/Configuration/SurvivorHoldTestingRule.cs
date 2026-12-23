using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<SurvivorHoldTestingRule>))]
public enum SurvivorHoldTestingRule
{
    /// <summary>A kept formation waits while any survivor stands, and 5 s after its last fight.</summary>
    Off,

    /// <summary>
    /// A kept formation waits only while a survivor stands within 45 authored units of a player or at a place no client reported, and 5 s
    /// after its last fight.
    /// </summary>
    Near,
}
