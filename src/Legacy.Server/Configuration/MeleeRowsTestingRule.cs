using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a Melee battlefield row carries under the map.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeleeRowsTestingRule>))]
public enum MeleeRowsTestingRule
{
    /// <summary>The Arena list's values.</summary>
    Placeholder,

    /// <summary>
    /// The two cities the battlefield lies between (<see cref="Game.WorldBattlefieldEdges"/>): the viewer's side in row +8 (left), the
    /// enemy's in +7.
    /// </summary>
    Cities,
}
