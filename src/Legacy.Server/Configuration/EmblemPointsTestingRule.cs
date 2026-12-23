using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What Modify ▸ Emblem (kind 2) of the Blacksmith's Simple Modification 229 and Detailed Modification 228 uses of a copy's modification
/// points, with <see cref="BlacksmithTestingRule.Modify"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<EmblemPointsTestingRule>))]
public enum EmblemPointsTestingRule
{
    /// <summary>An Emblem uses 2 modification points, which the saved copy keeps.</summary>
    Retail,

    /// <summary>
    /// An Emblem keeps the copy's used modification points and its saved usage; it still needs used + 2 ≤ usage / 51, as the client's type
    /// menu does.
    /// </summary>
    Free,

    /// <summary>Testing: no available modification points required for Emblem; saved usage and points are preserved.</summary>
    Unrestricted,
}
