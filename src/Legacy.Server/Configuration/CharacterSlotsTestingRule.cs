using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The characters an account may hold and the chooser slots its Login 01:01 reply shows (<see cref="Login.CharacterSlots"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CharacterSlotsTestingRule>))]
public enum CharacterSlotsTestingRule
{
    /// <summary>Two characters an account.</summary>
    Two = 2,

    Five = 5,
}
