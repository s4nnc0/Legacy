using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When a battle ends after its time limit or its tenth commander K.O..</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EndSettleTestingRule>))]
public enum EndSettleTestingRule
{
    Off,

    Withdrawals,
}
