using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The pages of the Main Commands menu that open only on a result of 1 or more (<see cref="Game.MainCommandPages"/>): Info ▸ Situation,
/// Force ▸ Force Info and Force Conflict Points, Orders and Good Governance.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<MainCommandsTestingRule>))]
public enum MainCommandsTestingRule
{
    /// <summary>14 01, 14 09, 14 0E and 14 0F are answered with the sequence and result 0, and no window opens.</summary>
    Off,

    /// <summary>The pages open: Situation with the Battle Results list, the Force pages with the world of the Campaign entry.</summary>
    Retail,
}
