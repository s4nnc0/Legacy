using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The party of up to four players (<see cref="Game.Party"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyTestingRule>))]
public enum PartyTestingRule
{
    /// <summary>Every party request reaches no handler and the room state carries no other member (wire 50 is 1).</summary>
    Off,

    /// <summary>The party requests go to <see cref="Game.Party"/> first; the room state carries the party block.</summary>
    Retail,
}
