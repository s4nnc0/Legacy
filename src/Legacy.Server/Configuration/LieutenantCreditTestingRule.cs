using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Who is credited when a lieutenant fells a player.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantCreditTestingRule>))]
public enum LieutenantCreditTestingRule
{
    /// <summary>Nobody: event 16 names the lieutenant's own object, which no client credits.</summary>
    None,

    /// <summary>The lieutenant's master: event 16 names the master's object and the fall is its commander K.O.</summary>
    Master,
}
