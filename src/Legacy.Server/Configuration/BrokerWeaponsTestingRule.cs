using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The rows of the Broker's List Weapons panel.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BrokerWeaponsTestingRule>))]
public enum BrokerWeaponsTestingRule
{
    /// <summary>
    /// Every saved copy must be a released catalog row with a unique id, the equipped id owned and at most 4 copies; otherwise the whole
    /// panel is refused.
    /// </summary>
    ReleasedOnly,

    /// <summary>
    /// Every saved copy is listed, the equipped one first, a copy of an unreleased catalog row with the row it has, as the Temper list and
    /// the arsenal pages show it.
    /// </summary>
    EveryCopy,
}
