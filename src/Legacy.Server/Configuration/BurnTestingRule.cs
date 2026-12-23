using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a burning actor loses Life.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BurnTestingRule>))]
public enum BurnTestingRule
{
    /// <summary>A burning actor loses no Life: the flame is its owner's alone.</summary>
    Off,

    /// <summary>A burning actor loses 4 Life every 0.25 s, never below 1, with no Musou and no K.O. for anyone.</summary>
    Ticks,
}
