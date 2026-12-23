using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The least Musou a Confront hit on one enemy earns.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusouMinimumTestingRule>))]
public enum MusouMinimumTestingRule
{
    Formula,

    /// <summary>As <see cref="Formula"/>, but a move of power 1 or more earns at least 1 per enemy struck.</summary>
    One,
}
