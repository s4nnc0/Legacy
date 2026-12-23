using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a town chat line becomes (<see cref="Game.TownChat"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TownChatTestingRule>))]
public enum TownChatTestingRule
{
    Echo,

    /// <summary>
    /// 0501 say: nothing back; 6A01 to every other player of the speaker's Generic scene with the speaker's peer id, its bare name and
    /// origin and the text.
    /// </summary>
    Retail,
}
