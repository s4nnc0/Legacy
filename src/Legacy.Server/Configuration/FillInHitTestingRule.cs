using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<FillInHitTestingRule>))]
public enum FillInHitTestingRule
{
    /// <summary>A player's hit takes a tenth of the fill-in's Life maximum, a fill-in's hit a tenth of the player's.</summary>
    Off,

    /// <summary>With <c>damage: formula</c>: the players' formula in both directions.</summary>
    Formula,
}
