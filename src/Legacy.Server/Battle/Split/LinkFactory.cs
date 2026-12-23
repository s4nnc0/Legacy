namespace Legacy.Server.Battle.Split;

/// <summary>The two ends of the link between the town and the Battle process.</summary>
public static class LinkFactory
{
    /// <summary>
    /// The Battle end: listens on <see cref="LinkSettings.Endpoint"/> (a port that cannot be bound throws here) and serves one town at a
    /// time.
    /// </summary>
    public static IBattleLinkServer StartServer(LinkSettings settings, LinkPeerInfo self, ReadOnlyMemory<byte> key,
        IBattleHealthSource health, Func<IReadOnlyList<LiveEntry>> live, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(live);
        return new LinkServer(settings, self, key, health, live, stop);
    }

    /// <summary>
    /// The town end: connects to <see cref="LinkSettings.Endpoint"/> on its own thread and connects again after every loss; mode Down until
    /// the first Welcome.
    /// </summary>
    public static IGameLinkClient StartClient(LinkSettings settings, LinkPeerInfo self, ReadOnlyMemory<byte> key,
        CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(self);
        return new LinkClient(settings, self, key, stop);
    }
}

/// <summary>A link that is not there: no socket, no thread, mode Down.</summary>
internal sealed class DownLink : IBattleLinkServer, IGameLinkClient
{
    public static readonly DownLink Instance = new();

    public int Port => 0;
    public bool Connected => false;
    public long LinkGen => 0;
    public int OutboxDepth => 0;
    public int SpillDepth => 0;
    public LinkMode Mode => LinkMode.Down;
    public string? ModeReason => "no link";
    public LinkHealth? LastHealth => null;
    public long HealthAgeMs => long.MaxValue;

    public Task<bool> DrainAsync(TimeSpan limit) => Task.FromResult(true);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
