using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The block list of the Friends class (<see cref="Game.FriendBlocks"/>), which exists only under testing.friends retail.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FriendBlocksTestingRule>))]
public enum FriendBlocksTestingRule
{
    /// <summary>No block can be made.</summary>
    Off,

    /// <summary>The block list as <see cref="Game.Friends"/> serves it: row 57, 040F / 0410 / 0411 and the block filters.</summary>
    Retail,
}
