using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The nine client settings bytes of a character (<see cref="Game.ClientDisplaySettings"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DisplaySettingsTestingRule>))]
public enum DisplaySettingsTestingRule
{
    /// <summary>03:01 carries Character Name Display 1, Name only; task 27 is refused (-1) and nothing is kept.</summary>
    NameOnly,

    /// <summary>
    /// Task 27 with nine bytes is kept per character and answered 0, and the character's next 03:01 carries them; a body of another length
    /// is refused (-1).
    /// </summary>
    Saved,
}
