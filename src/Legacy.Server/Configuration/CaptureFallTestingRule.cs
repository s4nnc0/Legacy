using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the clients see of a captured base's old garrison.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureFallTestingRule>))]
public enum CaptureFallTestingRule
{
    /// <summary>Event 33 for every role of the old garrison with event 6: its members vanish at once.</summary>
    Vanish,

    /// <summary>
    /// Every living member of the old garrison falls on every client (event 37 with 0 Life, then event 7: the death motion, the corpse, its
    /// removal), with no drop and no K.O.
    /// </summary>
    Fall,
}
