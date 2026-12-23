using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a fill-in AI officer's fall and its K.O. of a player count for under <see cref="FillInCombatTestingRule.On"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FillInCreditTestingRule>))]
public enum FillInCreditTestingRule
{
    Commander,

    Client,
}
