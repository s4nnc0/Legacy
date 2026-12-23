using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// To which seats the server's S2C events 30 and 31 of an NPC role (a change of the role's owner) and the relays of its event 36 may go
/// (<see cref="Battle.ArenaMatch"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<OwnerEventsTestingRule>))]
public enum OwnerEventsTestingRule
{
    All,

    /// <summary>
    /// Per seat the NPC roles whose event 29 reached its client since its bind (02:06), a lieutenant's role while the seat has seen the
    /// lieutenant.
    /// </summary>
    Bound,
}
