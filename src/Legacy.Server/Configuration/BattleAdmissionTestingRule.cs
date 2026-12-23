using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where the Battle probe 00:01 takes the character's owner from (<see cref="Battle.BattleAdmissionPolicy"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleAdmissionTestingRule>))]
public enum BattleAdmissionTestingRule
{
    /// <summary>The lease is taken, then the storage is asked whether the account owns the character.</summary>
    Storage,

    Lease,
}
