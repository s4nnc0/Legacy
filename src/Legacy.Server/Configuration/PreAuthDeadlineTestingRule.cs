using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>An absolute deadline on the unauthenticated phase of a connection (<see cref="Transport.PreAuthDeadline"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PreAuthDeadlineTestingRule>))]
public enum PreAuthDeadlineTestingRule
{
    /// <summary>No pre-authentication deadline: a connection keeps its service's own lifetime.</summary>
    Off,

    On,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreAuthDeadlineOptions
{
    /// <summary>Seconds from the accept to the key exchange.</summary>
    public int KeyExchangeSeconds { get; init; } = 10;

    /// <summary>
    /// Seconds a Login connection may stay after its key exchange (its screens); the default is the Login stay of ten minutes.
    /// </summary>
    public int LoginAccountSeconds { get; init; } = 600;

    /// <summary>Seconds from the key exchange to a valid Game login ticket; the client sends it within a second.</summary>
    public int GameLoginSeconds { get; init; } = 30;

    /// <summary>Seconds from the key exchange to a Battle admission (the probe 00:01); the client sends it within a second.</summary>
    public int BattleAdmissionSeconds { get; init; } = 30;
}
