using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TownWeatherTestingRule>))]
public enum TownWeatherTestingRule
{
    /// <summary>No 79:01; 03:01 carries the time bytes it carried before.</summary>
    Off,

    /// <summary>One schedule for every connection, from the server's clock.</summary>
    Cycle,
}
