using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The length and the letters of a character's name (<see cref="Login.CharacterNames"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CharacterNamesTestingRule>))]
public enum CharacterNamesTestingRule
{
    /// <summary>A name is any text of 1..30 UTF-8 bytes the storage takes, sent whole.</summary>
    Bytes30,

    /// <summary>03:04 and 03:01 take only a name of 1..10 letters of the client's font and refuse any other with -10310.</summary>
    Client10,
}
