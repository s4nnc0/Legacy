using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether each process keeps a small file of the players it holds (<see cref="Runtime.OnlinePlayers"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OnlineFileTestingRule>))]
public enum OnlineFileTestingRule
{
    Off,

    Write,
}
