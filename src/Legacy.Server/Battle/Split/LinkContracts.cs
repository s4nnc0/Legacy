using System.Net;

namespace Legacy.Server.Battle.Split;

/// <summary>The process a server runs as: the town (Login, Game, the rooms) or the battles.</summary>
public enum ServerRole
{
    Game,
    Battle,
}

/// <summary>What the town may do with the Battle process after the handshake.</summary>
public enum LinkMode
{
    Down,
    Place,
    SettleOnly,
    Refuse,
}

/// <summary>The type byte of a link frame.</summary>
public enum LinkType : byte
{
    Challenge = 0x01,
    Hello = 0x02,
    Welcome = 0x03,
    HandshakeRefused = 0x04,
    Ping = 0x10,
    Pong = 0x11,
    Status = 0x12,
    Ack = 0x13,
    CreateMatch = 0x20,
    Created = 0x21,
    Refused = 0x22,
    Revoke = 0x23,
    SourceClosed = 0x24,
    RetireSource = 0x25,
    Retired = 0x26,
    MatchFinished = 0x27,
    Armed = 0x28,
    Durable = 0x29,
    ReturnedToGame = 0x2A,
    MatchClosed = 0x2B,
    CreateSolo = 0x30,
    SoloFinished = 0x31,
    SoloCreated = 0x32,
    SoloRefused = 0x33,
    SoloArmed = 0x34,
    SoloDurable = 0x35,
    SoloRevoke = 0x36,
    SoloReturned = 0x37,
    SoloClosed = 0x38,
}

/// <summary>The limits and periods of one link, after validation (testing.battleProcessLink).</summary>
public sealed record LinkSettings(IPEndPoint Endpoint, int ResendMs, int ResendMaxMs, int StatusMaxAgeMs,
    int CreateTimeoutMs, int OutboxLimit, long OutboxBytes, string SpillDirectory, TimeSpan SpillMaxAge,
    int SpillLimit, long SpillBytes, int MaxRemoteMatches, int MaxRemoteSolos);

/// <summary>What one side tells the other in the handshake.</summary>
public sealed record LinkPeerInfo(Guid Epoch, Guid Mvid, int Major, int Minor, string SchemaHash,
    string Fingerprint, IReadOnlyDictionary<string, string> FingerprintParts, Guid? StorageIdentity);

/// <summary>The health of the Battle process, carried by every Pong and Status.</summary>
public sealed record LinkHealth(long PoolProbeAgeMs, int TickLagP99Ms, bool Accepting, bool Wedged,
    int ActiveMatches, int ActiveSolos, int Outbox, int Spill, int GcPauseMaxMs,
    int BattleConnections, long TickCount64);

/// <summary>One match or Campaign battle alive in the Battle process, listed in Welcome.</summary>
public sealed record LiveEntry(Guid Id, string Kind, Guid GameEpoch, string Phase);

/// <summary>The health of the Battle process; Snapshot never blocks, takes no lock and writes no line.</summary>
public interface IBattleHealthSource
{
    LinkHealth Snapshot();
}

/// <summary>The Battle side of the link: it listens on the loopback port and serves one town at a time.</summary>
public interface IBattleLinkServer : IAsyncDisposable
{
    int Port { get; }
    bool Connected { get; }
    long LinkGen { get; }
    int OutboxDepth { get; }
    int SpillDepth { get; }
    Task<bool> DrainAsync(TimeSpan limit);
}

/// <summary>The town side of the link: it connects to the Battle process and keeps the last health it heard.</summary>
public interface IGameLinkClient : IAsyncDisposable
{
    LinkMode Mode { get; }
    string? ModeReason { get; }
    LinkHealth? LastHealth { get; }
    long HealthAgeMs { get; }
    long LinkGen { get; }
}
