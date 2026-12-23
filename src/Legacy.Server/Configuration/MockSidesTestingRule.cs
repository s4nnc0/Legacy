using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which team a player joining the Clerk's Mock Battle (task 68, room mode 0) takes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MockSidesTestingRule>))]
public enum MockSidesTestingRule
{
    /// <summary>A side byte other than 0 is refused with 0xFFFF1079; a joiner takes the team with fewer players, team 1 on a tie.</summary>
    Fewest,

    /// <summary>
    /// A Mock Battle joiner takes the team its side byte names (0 the room's first team, 1 its second), the first free slot of it.
    /// </summary>
    Chosen,
}
