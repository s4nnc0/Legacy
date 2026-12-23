using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<SpiritsTestingRule>))]
public enum SpiritsTestingRule
{
    None = 0,

    /// <summary>The Spirits a player holds fill the free rows of the special page in Battle Preparations under item loans.</summary>
    Shelf = 1,

    /// <summary>The enemy general stands in a Campaign battle; when he falls and the battle is won, every winner gets his Spirit.</summary>
    Campaign = 2,

    /// <summary>The hits of a transformed player use the general's action set, as the client's own motions do.</summary>
    Moves = 4,
}
