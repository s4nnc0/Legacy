using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the Blacksmith's Temper (105) and Max Temper (456) cost.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BlacksmithCostTestingRule>))]
public enum BlacksmithCostTestingRule
{
    /// <summary>The list carries A = B = 0 and the held gems; a Temper takes the client's price and L+1 gems of the stat.</summary>
    Retail,

    /// <summary>The Temper and Max Temper lists carry A = 0 and B = 100 000.</summary>
    Free,
}
