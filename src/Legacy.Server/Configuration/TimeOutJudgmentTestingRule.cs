using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How a PvP battle is decided when its time runs out.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimeOutJudgmentTestingRule>))]
public enum TimeOutJudgmentTestingRule
{
    Knockouts,

    /// <summary>
    /// The Judgment the bootstrap announces decides alone: for Commander K.O.s (2) the commander scores give 3 / 4 and an equal score is a
    /// draw, 5; 14 / 15 are never sent.
    /// </summary>
    Judgment,

    Lobby,
}
