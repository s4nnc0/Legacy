using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How the server keeps what the players change, read once at the start by <see cref="Persistence.Gateway.PersistenceGateway.Wrap"/>.
/// </summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<PersistenceTestingRule>))]
public enum PersistenceTestingRule
{
    /// <summary>The storage itself.</summary>
    None = 0,

    /// <summary>
    /// A character's record (identity, appearance, weapons, House) answered from the read model of the storage, a version every write of
    /// that character raises after its commit.
    /// </summary>
    Cache = 1,

    /// <summary>
    /// On PostgreSQL a call of a player's thread gives up after 3 s to connect and 3 s per command, with 0.5 s for the cancel (the start's
    /// work 10 s).
    /// </summary>
    FailFast = 2,

    Merged = 4,

    /// <summary>
    /// The battle-result transaction of <see cref="Merged"/> on its own thread: the last packets go out at once, 64:02 and the Results
    /// lease once the result is committed.
    /// </summary>
    Queued = 8,

    /// <summary>
    /// A result the storage cannot take is written to a local journal (fsync) before its 64:02, and applied once at the next chance, also
    /// after a restart.
    /// </summary>
    Journal = 16,

    /// <summary>
    /// Values without worth (the last town position, a lieutenant choice) kept in memory and written in town, never from a battle.
    /// </summary>
    Checkpoints = 32,
}
