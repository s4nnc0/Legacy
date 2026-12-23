using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the server does with C2S event 46, the report of a blocked hit.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuardAdvancesTestingRule>))]
public enum GuardAdvancesTestingRule
{
    /// <summary>Event 46 is ignored: no relay, no heal, no damage.</summary>
    Off,

    /// <summary>Event 46 is relayed as event 15 is (S2C 36).</summary>
    Table,
}
