using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a ban (<c>account-ban</c>) does to an account that is already in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BanEnforcementTestingRule>))]
public enum BanEnforcementTestingRule
{
    /// <summary>A ban takes effect at the account's next 01:01; what is already in goes on.</summary>
    Off,

    Sweep,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BanEnforcementOptions
{
    /// <summary>Seconds between two reads of the banned accounts (5 to 600).</summary>
    public int SweepSeconds { get; init; } = 30;
}
