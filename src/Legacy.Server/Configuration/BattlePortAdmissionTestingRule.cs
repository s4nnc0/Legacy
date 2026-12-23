using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<BattlePortAdmissionTestingRule>))]
public enum BattlePortAdmissionTestingRule
{
    /// <summary>
    /// Every address is served, as on the town's own Battle port: each new connection gets the key exchange and the hello.
    /// </summary>
    Open,

    /// <summary>
    /// Only under testing.battleProcess separate and testing.acceptErrors continue (the start refuses it otherwise), and only on the Battle
    /// process's public port.
    /// </summary>
    LeasedAddresses,
}
