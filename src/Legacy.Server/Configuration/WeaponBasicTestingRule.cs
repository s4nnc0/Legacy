using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Basic Value deltas of the battle's weapon copy.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponBasicTestingRule>))]
public enum WeaponBasicTestingRule
{
    /// <summary>The deltas are shown in the Weapon Info only; no battle counts them (wire 24..37 carry the gear alone).</summary>
    Off,

    Battle,
}
