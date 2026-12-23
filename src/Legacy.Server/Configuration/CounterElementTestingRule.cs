using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the Elemental Guard's counter carries an element.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CounterElementTestingRule>))]
public enum CounterElementTestingRule
{
    /// <summary>A report with the counter flag (0x40) never scores an element or vorpal, whatever bit 0 says.</summary>
    Off,

    /// <summary>The counter is scored like any other hit.</summary>
    On,
}
