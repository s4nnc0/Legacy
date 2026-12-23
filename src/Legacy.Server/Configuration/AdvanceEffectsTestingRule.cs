using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Advanced Upgrades whose effect only the server can give.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AdvanceEffectsTestingRule>))]
public enum AdvanceEffectsTestingRule
{
    /// <summary>These advances run their timer and change nothing on the server.</summary>
    Off,

    Table,
}
