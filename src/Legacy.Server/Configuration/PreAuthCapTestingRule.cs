using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>A cap on how many connections of one port may be unauthenticated at once (<see cref="Transport.PreAuthDeadline"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PreAuthCapTestingRule>))]
public enum PreAuthCapTestingRule
{
    /// <summary>No separate cap: an unauthenticated connection holds a place under the port's own limit only.</summary>
    Off,

    /// <summary>At most <see cref="PreAuthCapOptions.PerPort"/> unauthenticated connections at once on one port.</summary>
    On,
}

/// <summary>
/// The numbers of <see cref="PreAuthCapTestingRule.On"/> (<c>"testing": { "preAuthCapValues": {... } }</c>), read only under On, where a
/// number below 1 refuses the start.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreAuthCapOptions
{
    /// <summary>Unauthenticated connections at once on one port; wide enough that a real login burst is never refused.</summary>
    public int PerPort { get; init; } = 1024;
}
