using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The lieutenants' skills that need the server's events.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantBuffsTestingRule>))]
public enum LieutenantBuffsTestingRule
{
    /// <summary>
    /// Iron Wall, Lethargy, Vision, Assist, Stealth and Confuse change nothing; the other lasting skills hold 10 s a cast.
    /// </summary>
    Off,

    /// <summary>
    /// Iron Wall, Vision, Stealth, Assist, Empower and Weaken act and are shown, Lethargy slows, Confuse empties the ring; every lasting
    /// skill holds 10 s a cast, and its end is sent.
    /// </summary>
    Wire,

    Withdraw,
}
