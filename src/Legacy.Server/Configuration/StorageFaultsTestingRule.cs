using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<StorageFaultsTestingRule>))]
public enum StorageFaultsTestingRule
{
    /// <summary>A storage failure is a fault like any other.</summary>
    Budget,

    /// <summary>
    /// A storage failure leaves its packet unanswered, with its line and its count in the summary, and is not counted toward the budget or
    /// the quarantine.
    /// </summary>
    Exempt,
}
