using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When the server's S2C event 38 may go to a seat for a role (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoleEventsTestingRule>))]
public enum RoleEventsTestingRule
{
    Legacy,

    Spawned,
}
