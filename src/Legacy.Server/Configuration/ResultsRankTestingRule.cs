using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ResultsRankTestingRule>))]
public enum ResultsRankTestingRule
{
    /// <summary>+56 stays 0 ("(1st)" on every row) unless testing.battleRewards retail writes it.</summary>
    Off,

    Retail,
}
