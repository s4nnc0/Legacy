namespace Legacy.Server.Configuration;

public sealed record BattleProcessLinkOptions
{
    /// <summary>The link's address: a loopback address, where the Battle process listens and the town connects.</summary>
    public string Address { get; init; } = "127.0.0.1";

    /// <summary>The link's TCP port (loopback only; never opened in a firewall).</summary>
    public int Port { get; init; } = 9102;

    /// <summary>The Battle process's public port, the one 6C01 names for a battle placed there.</summary>
    public int PublicPort { get; init; } = 9002;

    /// <summary>The link's shared key (32 random bytes as 64 hex digits), a full path.</summary>
    public string KeyPath { get; init; } = "";

    /// <summary>Matches the Battle process runs at once; above it a new match stays in the town.</summary>
    public int MaxRemoteMatches { get; init; } = 64;

    /// <summary>Campaign battles the Battle process runs at once.</summary>
    public int MaxRemoteSolos { get; init; } = 128;

    /// <summary>How long the town waits for Created after CreateMatch before the match starts in the town.</summary>
    public int CreateTimeoutMs { get; init; } = 2000;

    /// <summary>How long a finished match's seats wait for the town's Armed before they are closed.</summary>
    public int SettleCapSeconds { get; init; } = 60;

    /// <summary>How long 64:02 waits for Durable once the result is armed.</summary>
    public int DurableCapSeconds { get; init; } = 15;

    /// <summary>How long a launched member's town connection waits for RetireSource before the town retires it.</summary>
    public int RetireCapSeconds { get; init; } = 120;

    /// <summary>How long a seat waits after Armed for its player's Results login (the Results lease is 75 s).</summary>
    public int ReturnCapSeconds { get; init; } = 76;

    /// <summary>How long a finished match's seats stay registered in the Battle process.</summary>
    public int SeatLingerSeconds { get; init; } = 150;

    /// <summary>The first wait before an unacknowledged link message is sent again (doubling up to 30 s).</summary>
    public int ResendMs { get; init; } = 5000;

    /// <summary>The oldest Battle health (Pong or Status) the town still places a match by.</summary>
    public int StatusMaxAgeMs { get; init; } = 3000;

    /// <summary>The Battle process's timer lag (p99) above which a new match stays in the town.</summary>
    public int TickLagLimitMs { get; init; } = 50;

    /// <summary>Link messages waiting for their acknowledgement, at most.</summary>
    public int OutboxLimit { get; init; } = 4096;

    /// <summary>The directory of unacknowledged results on disk (a full path).</summary>
    public string SpillPath { get; init; } = "";

    /// <summary>A spilled result older than this many days is never sent again (at most the result journal's 7 days).</summary>
    public int SpillMaxAgeDays { get; init; } = 7;

    /// <summary>Where a match goes when the Battle process cannot take it.</summary>
    public BattleProcessFallback Fallback { get; init; } = BattleProcessFallback.InProcess;
}
