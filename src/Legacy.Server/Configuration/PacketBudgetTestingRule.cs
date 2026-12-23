using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How many packets a second one connection may have served (<see cref="Transport.PacketBudget"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PacketBudgetTestingRule>))]
public enum PacketBudgetTestingRule
{
    /// <summary>No limit: every packet a connection sends reaches its handler, at any rate.</summary>
    None,

    /// <summary>A token bucket per connection (Game 100 a second with a burst of 1 000, Battle 60 with 600, Login 5 with 20).</summary>
    Throttle,
}
