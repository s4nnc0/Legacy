using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How many connections one address may hold at once on one port of <c>TcpService</c> (Login, Game, Battle and the launcher manifest).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectionLimitsTestingRule>))]
public enum ConnectionLimitsTestingRule
{
    /// <summary>No limit: every accepted connection gets its line, its key agreement and its handler.</summary>
    None,

    PerAddress,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConnectionLimitOptions
{
    /// <summary>Connections at once from one address on one port; wide enough for players behind one NAT.</summary>
    public int PerAddress { get; init; } = 32;

    /// <summary>Connections at once on one port, every address together.</summary>
    public int Total { get; init; } = 2000;
}
