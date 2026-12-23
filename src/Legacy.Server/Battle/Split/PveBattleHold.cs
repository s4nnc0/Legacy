namespace Legacy.Server.Battle.Split;

internal static class RemotePve
{
    private static BattlePveLink? _active;

    /// <summary>The Campaign link of the Battle process (one per process); the returned registration ends it.</summary>
    internal static IDisposable Activate(BattlePveLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (Interlocked.CompareExchange(ref _active, link, null) is not null)
            throw new InvalidOperationException("A Campaign link is already active in this process.");
        return new Activation(link);
    }

    /// <summary>Whether a Campaign link is active (false in the town's process).</summary>
    internal static bool Active => Volatile.Read(ref _active) is not null;

    /// <summary>
    /// True when the session's 64:02, 64:03 and 64:04 are held for the town's arming (the protocol then sends only the packets so far).
    /// </summary>
    public static bool TryHoldCampaignOutcome(BattleSessionContext session, List<byte[]> responses, byte outcome) =>
        Volatile.Read(ref _active) is { } link && session is not null && responses is not null && link.TryHold(session, outcome);

    private sealed class Activation(BattlePveLink link) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Interlocked.CompareExchange(ref _active, null, link);
        }
    }
}
