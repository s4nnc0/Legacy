using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a base's fences (structure kind 16) break under players' hits.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FenceTestingRule>))]
public enum FenceTestingRule
{
    /// <summary>Every hit on a fence is ignored: the fences of the fake camps never break.</summary>
    Solid,

    /// <summary>
    /// A fence has 40 Life; a player's hit takes the structure damage, event 3 shows what is left, and at 0 event 46 breaks it on every
    /// client (no collision, no drop, no K.O.).
    /// </summary>
    Break,
}
