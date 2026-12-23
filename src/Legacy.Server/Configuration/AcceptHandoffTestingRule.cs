using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<AcceptHandoffTestingRule>))]
public enum AcceptHandoffTestingRule
{
    /// <summary>
    /// On the port's accept loop: the next connection of the port is accepted only after the previous one has written its line, run ModPow
    /// (4-5 ms) and sent its hello.
    /// </summary>
    Inline,

    /// <summary>
    /// The accept loop hands each connection to the thread pool before its first line and goes straight back to accepting; the connection's
    /// own work is unchanged.
    /// </summary>
    Pool,

    PoolLoginWorkers,
}
