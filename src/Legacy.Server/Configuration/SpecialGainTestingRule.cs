using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a special upgrade (one blue bar of a stat, <see cref="SpecialChanceTestingRule"/>) adds.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SpecialGainTestingRule>))]
public enum SpecialGainTestingRule
{
    /// <summary>The bars are shown only.</summary>
    Off,

    /// <summary>Every bar of a stat adds 1 to that stat's upgrade value.</summary>
    Rise,
}
