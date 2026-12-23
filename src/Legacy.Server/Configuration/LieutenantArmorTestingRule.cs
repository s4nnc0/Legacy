using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The armor of a lieutenant by its master's Lieutenant upgrade.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantArmorTestingRule>))]
public enum LieutenantArmorTestingRule
{
    /// <summary>The client's own: 0 at every level.</summary>
    Off,

    /// <summary>Hyper armor (5) from the first Lieutenant upgrade on, while the lieutenant stands.</summary>
    Hyper,
}
