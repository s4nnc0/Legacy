using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>The town's half of the matches placed in the Battle process (<see cref="BattleProcessTestingRule.Separate"/>).</summary>
public static class GameSplit
{
    private static GameMatchLink? _current;

    /// <summary>The town's match link under separate; null under inProcess.</summary>
    internal static GameMatchLink? Current => Volatile.Read(ref _current);

    /// <summary>Under separate, right after the link client started.</summary>
    internal static void Install(LinkClient client, BattleProcessLinkOptions link, GameConnectionRegistry connections,
        GameReturnRegistry returns, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(link);
        var gateway = repository as IBattleResultGateway ?? throw new InvalidDataException(
            "testing.persistence: the town's storage has no result queue under testing.battleProcess separate (a result of the " +
            $"Battle process is handed to it without waiting); the storage is {repository?.GetType().Name ?? "none"}.");
        var settings = GameSplitSettings.Of(link);
        var split = new GameMatchLink(client, settings, connections, returns, gateway, (repository as PersistenceGateway)?.Journal);
        // testing.battleTell live: the names a line out of a battle is looked up by (LinkTells.cs).
        if (BattleTell.Live) LinkTells.UseRepository(repository);
        ArenaRoomRegistry.SeedGenerations(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Use(split);
        ConsoleLog.Info($"Battle process (town): matches are placed in the Battle process on port {settings.PublicPort} while the " +
            $"link is in mode Place and healthy (Created within {settings.CreateTimeoutMs} ms, else the match starts in the town); " +
            $"launches run on {GameLaunchScheduler.Threads} launch threads; a launched connection is closed by the town " +
            $"{settings.RetireCapSeconds} s after the launch at the latest.");
    }

    /// <summary>Makes <paramref name="split"/> the town's match link (null: none), ending the one before it.</summary>
    internal static void Use(GameMatchLink? split)
    {
        var before = Interlocked.Exchange(ref _current, split);
        if (!ReferenceEquals(before, split))
            before?.Dispose();
    }

    /// <summary>Back to inProcess: no match link, no launch thread.</summary>
    internal static void Reset() => Use(null);
}

/// <summary>The limits the town's half reads from <c>testing.battleProcessLink</c>.</summary>
internal sealed record GameSplitSettings(int PublicPort, int CreateTimeoutMs, int SettleCapSeconds, int DurableCapSeconds,
    int RetireCapSeconds, int ReturnCapSeconds, int SeatLingerSeconds, int StatusMaxAgeMs, int TickLagLimitMs, int OutboxLimit,
    int MaxRemoteMatches)
{
    /// <summary>The lifetime of a Battle lease the Battle process arms for a member (as the town's own, 60 s).</summary>
    public const int HandoffSeconds = Game.FirstBattleWireCodec.HandoffLifetimeSeconds;

    public static GameSplitSettings Of(BattleProcessLinkOptions link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new GameSplitSettings(link.PublicPort, link.CreateTimeoutMs, link.SettleCapSeconds, link.DurableCapSeconds,
            link.RetireCapSeconds, link.ReturnCapSeconds, link.SeatLingerSeconds, link.StatusMaxAgeMs, link.TickLagLimitMs,
            link.OutboxLimit, link.MaxRemoteMatches);
    }

    /// <summary>
    /// The Results lease of a seat armed from the Battle process: 60 s plus durableCapSeconds, so a client still has 60 s for its Results
    /// login after a 64:02 that waited for Durable.
    /// </summary>
    public TimeSpan ResultsLease => TimeSpan.FromSeconds(60 + DurableCapSeconds);

    /// <summary>How long the Results board expects a seat armed from the Battle process.</summary>
    public TimeSpan PresenceWindow(TimeSpan joinWindow) =>
        joinWindow <= TimeSpan.Zero || joinWindow == Timeout.InfiniteTimeSpan ? joinWindow : joinWindow + TimeSpan.FromSeconds(DurableCapSeconds);

    /// <summary>
    /// How long a placed match its Battle process (the same epoch) no longer listed at a Welcome is kept for its MatchClosed: as long as
    /// its stand-ins live.
    /// </summary>
    public TimeSpan UnlistedLife { get; init; } = GameResultsProxy.Life;

    /// <summary>A Revoke waits for its Ack as long as the Battle process keeps a seat.</summary>
    public TimeSpan RevokeLife => TimeSpan.FromSeconds(SeatLingerSeconds);

    /// <summary>A ReturnedToGame waits for its Ack at least 80 s and past returnCapSeconds.</summary>
    public TimeSpan ReturnedLife => TimeSpan.FromSeconds(Math.Max(80, ReturnCapSeconds + 4));

    /// <summary>An earlier launch the town gave up is named in the next CreateMatch of its players while its leases can live.</summary>
    public long SupersedeMs => (HandoffSeconds * 1000L) + CreateTimeoutMs;
}
