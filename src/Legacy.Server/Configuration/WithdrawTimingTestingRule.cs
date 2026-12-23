using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When the other clients get a fall's withdrawal, S2C event 19.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WithdrawTimingTestingRule>))]
public enum WithdrawTimingTestingRule
{
    Revive,

    /// <summary>
    /// When the fallen player's own client reports its corpse gone: C2S 17 with role 0, which the client sends only at the end of its own
    /// corpse.
    /// </summary>
    Corpse,
}
