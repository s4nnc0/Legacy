using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ArsenalRankTestingRule>))]
public enum ArsenalRankTestingRule
{
    /// <summary>Line k of the arsenal at rank k mod 6, or the nearest lent rank below it.</summary>
    Mixed,

    /// <summary>Every line at its highest lent rank.</summary>
    Six,
}
