using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Advanced Upgrade of weapon class 21 (Battle Spear 241..246, Flute 247..252).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LuckTestingRule>))]
public enum LuckTestingRule
{
    Fixed,

    Random,
}
