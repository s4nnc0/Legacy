using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the town keeps the address every account login came from (<see cref="Login.LoginIpHistory"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoginIpHistoryTestingRule>))]
public enum LoginIpHistoryTestingRule
{
    /// <summary>Nothing is kept: no table, no query, no thread, no line; the Login read loop reads one flag.</summary>
    Off,

    /// <summary>With <c>storage.provider</c> postgres.</summary>
    Record,
}
