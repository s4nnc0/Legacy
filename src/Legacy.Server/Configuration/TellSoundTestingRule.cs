using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The packet in which a tell reaches the character it is for (<see cref="Game.TellSound"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TellSoundTestingRule>))]
public enum TellSoundTestingRule
{
    /// <summary>6A08: the line without a sound.</summary>
    Off,

    /// <summary>6A06: the line with the sound.</summary>
    Retail,
}
