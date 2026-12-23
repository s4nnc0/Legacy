using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How fast one source address may open new connections on a port of <c>TcpService</c> (Login, Game, Battle and the launcher manifest).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectionRatesTestingRule>))]
public enum ConnectionRatesTestingRule
{
    /// <summary>No rate, only the concurrent count of <see cref="ConnectionLimitsTestingRule"/>.</summary>
    Off,

    /// <summary>A token bucket per source address, checked in the accept loop before the connection is handed on.</summary>
    PerAddress,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConnectionRateOptions
{
    /// <summary>New connections one address may open a second once its burst is spent; a login + town + battle is about one.</summary>
    public int Rate { get; init; } = 10;

    /// <summary>New connections one address may open at once; wide enough for several players behind one NAT.</summary>
    public int Burst { get; init; } = 30;
}
