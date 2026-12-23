using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Byte 8 of the five Game endpoint records of the 02:03 server list (<see cref="Login.ServerListKeys"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ServerListKeysTestingRule>))]
public enum ServerListKeysTestingRule
{
    /// <summary>The record's place plus one: 1, 2, 3, 4, 5 whatever the scenario.</summary>
    Index,

    Forces,
}
