using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the battle's weather does to the element's share of a hit and to the burn.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherDamageTestingRule>))]
public enum WeatherDamageTestingRule
{
    /// <summary>The weather changes no damage.</summary>
    Off,

    /// <summary>
    /// In rain and snow the fire share is 0 and a burn takes 1 Life a quarter second instead of 4; Wind and Lightning × 1.25; in snow Ice ×
    /// 1.5.
    /// </summary>
    Multiplier,
}
