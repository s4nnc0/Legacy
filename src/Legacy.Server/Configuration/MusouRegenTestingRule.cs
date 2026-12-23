using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How the Musou gauge refills without hits.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusouRegenTestingRule>))]
public enum MusouRegenTestingRule
{
    /// <summary>The charge stance gives 4 a second whatever the upgrades; nothing refills the gauge on its own.</summary>
    Off,

    Table,
}
