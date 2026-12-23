using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How often the Blacksmith's Temper grants a special upgrade, one blue bar of the tempered stat, only with
/// <see cref="BlacksmithTestingRule.Specials"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SpecialChanceTestingRule>))]
public enum SpecialChanceTestingRule
{
    /// <summary>A Temper of a stat below 4 bars grants one when a roll out of 226 is below 15.</summary>
    Retail,

    /// <summary>Every Temper of a stat below 4 bars grants one (the roll is 0); a stat at 4 bars gets none, as under retail.</summary>
    Always,
}
