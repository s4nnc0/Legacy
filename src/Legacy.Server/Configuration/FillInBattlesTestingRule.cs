using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which battles get fill-in AI officers at their empty places p0..p7 (testing.fillIns standing or driven).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FillInBattlesTestingRule>))]
public enum FillInBattlesTestingRule
{
    /// <summary>Fill-ins only in a Melee Confront (mode 1); a Mock Battle or an Arena has none.</summary>
    Melee,

    /// <summary>Also a Mock Battle (mode 0) and an Arena (mode 16) launched with one team (testing.roomStart anyTeam).</summary>
    Alone,

    /// <summary>
    /// As <see cref="Alone"/>, and a Mock Battle or an Arena with a player in each team: every empty place of both teams, each team's
    /// places owned by its own players, as in a Melee Confront.
    /// </summary>
    All,

    /// <summary>A Mock Battle (mode 0) or an Arena (mode 16) that one player launched alone (testing.roomStart anyTeam).</summary>
    OnePlayer,
}
