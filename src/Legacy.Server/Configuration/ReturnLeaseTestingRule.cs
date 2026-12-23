using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What arming a Results return does when the character still holds the House lease of its previous Arena/Confront Results exit
/// (<see cref="Battle.GameReturnRegistry"/>, <see cref="Battle.ReturnLeasePolicy"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReturnLeaseTestingRule>))]
public enum ReturnLeaseTestingRule
{
    /// <summary>Any live lease refuses a new one.</summary>
    Strict,

    /// <summary>
    /// A Results lease replaces a House lease that carries no result (the one the in-session Arena/Confront Results exit arms only for a
    /// reconnect).
    /// </summary>
    ResultsOverHouse,

    /// <summary>
    /// As <see cref="ResultsOverHouse"/>, and a newer battle's Results lease also replaces the unconsumed Results lease of an older
    /// Arena/Confront battle of the same character.
    /// </summary>
    NewestWins,
}
