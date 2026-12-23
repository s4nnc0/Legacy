using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The House Forge (<see cref="Game.HouseForge"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ForgeTestingRule>))]
public enum ForgeTestingRule
{
    /// <summary>No Add Element row on any furniture, no Ore row at the Antiques Dealer.</summary>
    Off,

    /// <summary>
    /// A placed Forge's menu carries Add Element (291): the weapon list, the orb panel, the confirm with the client's own rate and the
    /// result.
    /// </summary>
    House,

    /// <summary>As <see cref="House"/>, and every success on a weapon below 5 elemental blue bars adds one bar (7:1122).</summary>
    HouseBlueBar,
}
