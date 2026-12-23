using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The rows of the other players on the loading screen of a battle (<see cref="Battle.LoadingRows"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoadingRowsTestingRule>))]
public enum LoadingRowsTestingRule
{
    /// <summary>No 64:05: the other players' rows stay on "Connecting...".</summary>
    Off,

    /// <summary>64:05 with state 4 for each player who has loaded, to the players of the match who still load.</summary>
    Ready,
}
