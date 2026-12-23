using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Modify ▸ Basic Value (kind 0) and Increase Value (kind 1) of the Blacksmith's Simple Modification 229 and Detailed Modification 228,
/// with <see cref="BlacksmithTestingRule.Modify"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModifyValuesTestingRule>))]
public enum ModifyValuesTestingRule
{
    /// <summary>Basic and Increase Value are refused.</summary>
    Off,

    Retail,
}
