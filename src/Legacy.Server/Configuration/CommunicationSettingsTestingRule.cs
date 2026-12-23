using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Communication Settings (<see cref="Game.CommunicationSettings"/>), the client's task 21: 0322 opens the window with the character's
/// stored block of 442 bytes and the weapon marks, 0323 saves it.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommunicationSettingsTestingRule>))]
public enum CommunicationSettingsTestingRule
{
    /// <summary>0322 is answered empty, 0323 reaches no handler and no stored setting changes a line.</summary>
    Off,

    /// <summary>0322 and 0323 are served and stored per character.</summary>
    Retail,
}
