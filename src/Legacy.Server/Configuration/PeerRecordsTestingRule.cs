using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<PeerRecordsTestingRule>))]
public enum PeerRecordsTestingRule
{
    /// <summary>One storage read per request, on the requesting connection while it holds its send gate.</summary>
    Direct,

    /// <summary>
    /// From the character read model of the storage (<see cref="Persistence.CharacterRecordCache"/>), checked against a version every write
    /// of that character raises after its commit.
    /// </summary>
    Cached,

    CachedWarm,
}
