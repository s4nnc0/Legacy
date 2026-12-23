using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<FlushPullMode>))]
public enum FlushPullMode
{
    /// <summary>No S2C 73 is sent.</summary>
    Off,

    /// <summary>
    /// A seat that owns an NPC role or its lieutenant near another player gets S2C 73 at most once per flushPullMs while it has been silent
    /// for flushPullMs.
    /// </summary>
    Watched,
}
