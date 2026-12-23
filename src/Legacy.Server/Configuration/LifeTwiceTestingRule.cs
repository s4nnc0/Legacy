using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When the doubled Life maximum of Advanced Upgrade type 15 (Toughness, "HP MAX X2": Crescent Blade, Battle Axe) ends.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LifeTwiceTestingRule>))]
public enum LifeTwiceTestingRule
{
    /// <summary>No event 23 is sent: the doubled maximum lasts until the end of the match, on the server and on every client.</summary>
    Match,

    /// <summary>
    /// The doubled maximum ends with the participant's advance timer (a renewed advance extends it, at most 50 s) or at its fall (the fall
    /// clears the timer).
    /// </summary>
    Timer,
}
