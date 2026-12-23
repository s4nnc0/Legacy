using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How often the Login account login 01:01 is checked.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoginLimitsTestingRule>))]
public enum LoginLimitsTestingRule
{
    /// <summary>Every 01:01 is checked; an unknown name is answered without the password check, sooner than a wrong password.</summary>
    None,

    PerAddress,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LoginLimitOptions
{
    /// <summary>Account logins one address may send at once; wide enough for players behind one NAT.</summary>
    public int AddressBurst { get; init; } = 30;

    /// <summary>Tokens an address gets back a minute.</summary>
    public int AddressPerMinute { get; init; } = 30;

    /// <summary>Account logins that may name one account from one address at once (a login gives its token back).</summary>
    public int NameBurst { get; init; } = 6;

    /// <summary>Tokens an account name gets back a minute at one address.</summary>
    public int NamePerMinute { get; init; } = 6;

    /// <summary>
    /// Account logins that may name one account at once from every address together, an address it logged in from before aside (a login
    /// gives its token back).
    /// </summary>
    public int NameTotalBurst { get; init; } = 30;

    /// <summary>Tokens an account name gets back a minute over every address together.</summary>
    public int NameTotalPerMinute { get; init; } = 30;

    /// <summary>The earliest answer of a refused 01:01, in milliseconds after it came (0 to 10,000).</summary>
    public int RejectFloorMs { get; init; } = 250;
}
