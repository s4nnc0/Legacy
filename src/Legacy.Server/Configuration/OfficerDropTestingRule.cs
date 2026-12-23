using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a named field officer drops when it carries no chest.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OfficerDropTestingRule>))]
public enum OfficerDropTestingRule
{
    /// <summary>Two meat buns (kind 18, +50 each), 40 units left and right of the place.</summary>
    Buns,

    /// <summary>The double steamed bun is one item of +100 that officers drop.</summary>
    DoubleBun,
}
