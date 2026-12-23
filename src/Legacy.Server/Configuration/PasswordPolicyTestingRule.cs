using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a password must be and how many wrong ones an account name takes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PasswordPolicyTestingRule>))]
public enum PasswordPolicyTestingRule
{
    /// <summary>Any password that is not empty; no daily limit on wrong ones.</summary>
    Off,

    Enforce,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PasswordPolicyOptions
{
    /// <summary>The fewest characters (Unicode code points) of a new password (8 to 13, well below the 32 the client sends).</summary>
    public int MinLength { get; init; } = 10;

    public int FailedLoginsPerDay { get; init; } = 200;

    /// <summary>The earliest answer of a 01:01 the daily limit refuses, in milliseconds after it came (0 to 10,000).</summary>
    public int RejectFloorMs { get; init; } = 250;
}
