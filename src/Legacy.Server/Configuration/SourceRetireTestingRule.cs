using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Where the Battle bootstrap retires its source Game connection one second after the bootstrap answer
/// (<see cref="Battle.SourceRetirement"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SourceRetireTestingRule>))]
public enum SourceRetireTestingRule
{
    /// <summary>
    /// On the Battle read loop: after the bootstrap answer the loop waits the second and retires the Game connection, and reads nothing
    /// meanwhile.
    /// </summary>
    Inline,

    /// <summary>Beside the read loop.</summary>
    Detached,
}
