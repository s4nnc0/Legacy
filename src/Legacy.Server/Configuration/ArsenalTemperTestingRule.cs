using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ArsenalTemperTestingRule>))]
public enum ArsenalTemperTestingRule
{
    /// <summary>The tempered copy stays the arsenal copy; the next arsenal equip of another weapon drops it and its Temper.</summary>
    Lost,

    Keep,
}
