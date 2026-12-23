using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where the Game login 00:01 takes the character's owner from (<see cref="Game.GameAdmissionPolicy"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GameAdmissionTestingRule>))]
public enum GameAdmissionTestingRule
{
    /// <summary>The ticket (or lease) is taken, then the storage is asked whether the account owns the character.</summary>
    Storage,

    Lease,
}
