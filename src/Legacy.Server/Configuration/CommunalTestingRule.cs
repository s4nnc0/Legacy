using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The Communal Forge and the Communal Loom in the middle of the Wei, Wu and Shu Markets (<see cref="Game.CityCommunal"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommunalTestingRule>))]
public enum CommunalTestingRule
{
    /// <summary>The Markets announce the scene file's handles alone; a click on a communal object gets its bare 0A10.</summary>
    Off,

    /// <summary>The Communal Forge of each Market is announced and opens Add Element (300).</summary>
    Forge,

    /// <summary>
    /// As <see cref="Forge"/>, and the Communal Loom of each Market is announced and opens Dye (296) and Add Element (297).
    /// </summary>
    ForgeLoom,
}
