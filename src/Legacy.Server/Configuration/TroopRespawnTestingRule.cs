using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopRespawnTestingRule>))]
public enum TroopRespawnTestingRule
{
    /// <summary>A field formation comes back 15 s after its captain fell (the Campaign's 20 s after its last member).</summary>
    Off,

    /// <summary>A field formation comes back 40 s after its captain fell, with the holds of its survivors.</summary>
    Timer,

    /// <summary>
    /// As <see cref="Timer"/>, and not while a living player whose client reported its place stands within 45 authored units of the
    /// formation's home; it comes back in the first step nobody does.
    /// </summary>
    Blocks,
}
