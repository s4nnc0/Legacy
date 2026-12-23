using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What is left in the server's log of an exception no code caught (<c>Diagnostics.LastChance</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LastChanceTestingRule>))]
public enum LastChanceTestingRule
{
    /// <summary>
    /// No handler: an exception that leaves a thread or a timer callback ends the process with the runtime's own text on the standard error
    /// only.
    /// </summary>
    None,

    /// <summary>
    /// An exception no code caught is one ERROR line (thread, type, message, inner exceptions, stack) written and drained before the
    /// process ends.
    /// </summary>
    Log,
}
