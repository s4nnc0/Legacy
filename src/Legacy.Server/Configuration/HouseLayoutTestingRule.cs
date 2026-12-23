using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The House furniture a new character starts with (<see cref="Game.NewCharacterFurniture"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HouseLayoutTestingRule>))]
public enum HouseLayoutTestingRule
{
    /// <summary>A new character has no rows: its House shows <c>scene-routes.json</c> "house" sceneObjects.</summary>
    Starter,

    Template,
}
