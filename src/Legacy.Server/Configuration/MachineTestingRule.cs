using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<MachineTestingRule>))]
public enum MachineTestingRule
{
    /// <summary>Every hit on a machine is ignored: the machines never break.</summary>
    Solid,

    /// <summary>A machine has 500 Life; only the base's enemies may hit it, both teams at a neutral base.</summary>
    Break,
}
