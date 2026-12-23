using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the record of the Character panel's 03:12 reply carries.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CharacterInfoTestingRule>))]
public enum CharacterInfoTestingRule
{
    Empty,

    /// <summary>
    /// The same record with the character's gold at record +8 (bytes 20..23 of the reply), big-endian and clamped to 0..int.MaxValue as the
    /// Merchant's catalog writes it.
    /// </summary>
    Gold,
}
