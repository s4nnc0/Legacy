using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<GamePushesTestingRule>))]
public enum GamePushesTestingRule
{
    /// <summary>One pool task per push and recipient.</summary>
    TaskPerPush,

    /// <summary>
    /// One FIFO per Game connection, filled on the thread that decides the push and emptied by one drain per wave, so a connection receives
    /// its pushes in the order they were decided.
    /// </summary>
    Ordered,
}
