using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When the pushes to a seat that has just populated may go out.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PushArmingTestingRule>))]
public enum PushArmingTestingRule
{
    /// <summary>At once: a push can reach the client between the packets of its population answer.</summary>
    Off,

    /// <summary>
    /// A seat's pushes wait from its population until its first report, which sends them in their order before any later push; one line per
    /// arming.
    /// </summary>
    Report,
}
