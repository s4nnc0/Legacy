using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Create Guild at a general in his office (<see cref="Game.GuildCreation"/>; row 244: 0C13, then 0C18 with the name and 0C01 with the name
/// and the motto).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuildCreationTestingRule>))]
public enum GuildCreationTestingRule
{
    /// <summary>0C01 ends with -1715.</summary>
    Off,

    /// <summary>0C01 forms a guild of its one Master: one per character, a free name of 1 to 16 printable ASCII characters.</summary>
    Simple,
}
