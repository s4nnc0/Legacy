using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How a PvP battle writes its lieutenant and NPC field lines.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleLogTestingRule>))]
public enum BattleLogTestingRule
{
    Legacy,

    /// <summary>
    /// A lieutenant's fall, an NPC it fells and every line with a player always; its other NPC lines capped at 150; call lines and the call
    /// event (C2S 5) uncapped in local time.
    /// </summary>
    Split,
}
