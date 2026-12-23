using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcAskTestingRule>))]
public enum NpcAskTestingRule
{
    /// <summary>
    /// A blocked player asks room for the first group it waits for (a garrison for all its waiting members); every role in its quarantine
    /// counts against every player's need.
    /// </summary>
    Head,

    HeadView,

    Ahead,
}
