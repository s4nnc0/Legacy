using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The name of a player's guild on its body (<see cref="Game.GuildTag"/>): the guild field of 03:0F and its change while the body stands
/// there, 6829.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuildNamesTestingRule>))]
public enum GuildNamesTestingRule
{
    /// <summary>The guild field of every 03:0F is empty and 6829 is never sent.</summary>
    Off,

    /// <summary>03:0F of a member carries its guild's name; 6829 tells its scene when it joins, leaves or its guild ends.</summary>
    Retail,
}
