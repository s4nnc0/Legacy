using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The guild (<see cref="Game.Guild"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuildTestingRule>))]
public enum GuildTestingRule
{
    /// <summary>No 7105 is sent, so the Guild menus stay closed, and the class-0C guild requests end.</summary>
    Off,

    /// <summary>The guild block at the first town entry, the menu row 253 on a player and every class-0C request answered.</summary>
    Retail,
}
