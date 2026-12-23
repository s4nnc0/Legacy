using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How a Game connection's client learns the other players' bodies of the town scene it enters (<see cref="Game.PeerInterest"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SceneEntryTestingRule>))]
public enum SceneEntryTestingRule
{
    Legacy,

    /// <summary>Only with <see cref="GamePushesTestingRule.Ordered"/>.</summary>
    Reconcile,
}
