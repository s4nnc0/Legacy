namespace Legacy.Server.Game;

/// <summary>The town's shout beyond one scene.</summary>
public static partial class ScenePresence
{
    /// <summary>Town-wide shouts of one connection at once; one more every <see cref="TownShoutMilliseconds"/>.</summary>
    public const int TownShoutsAtOnce = 3;

    /// <summary>The time in milliseconds that gives one connection one more town-wide shout.</summary>
    public const int TownShoutMilliseconds = 2000;

    /// <summary>Town-wide shouts of every connection together in one second of the clock.</summary>
    public const int TownShoutsPerSecond = 5;

    // The town's count in the current second of the clock, under Gate.
    private static long _townShoutSecond;
    private static int _townShoutCount;

    /// <summary>
    /// What <see cref="RelayTown"/> did: the listeners of the speaker's scene and of the other scenes that were notified, and whether a
    /// bound kept a shout of a body in a Generic scene to that scene.
    /// </summary>
    internal readonly record struct TownReach(int Near, int Far, bool Held)
    {
        /// <summary>testing.chatRates: a held shout over the connection's rate or its scene's cap; it reached no one.</summary>
        public bool Dropped { get; init; }
    }

    /// <summary><see cref="RelayAmong"/> for the whole town.</summary>
    internal static TownReach RelayTown(long connectionId, Func<long> clock, Func<ChatPeer, ChatPeer, bool>? hears,
        Func<ChatPeer, (IReadOnlyList<byte[]> Near, IReadOnlyList<byte[]> Far)> build, string what)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(build);
        ChatPeer speaker;
        List<(Entry Entry, ChatPeer Peer)> near;
        List<(Entry Entry, ChatPeer Peer)> far = [];
        bool town;
        lock (Gate)
        {
            if (!Entries.TryGetValue(connectionId, out var entry) || entry.SceneKey == 0)
                return default;
            speaker = PeerOf(entry);
            var visible = Visible(entry.SceneKey, connectionId);
            near = [.. visible.Select(other => (other, PeerOf(other)))];
            town = AdmitTownShout(entry, clock());
            if (town)
            {
                var seen = new HashSet<Entry>(visible, ReferenceEqualityComparer.Instance);
                foreach (var other in Entries.Values)
                {
                    if (other.SceneKey != 0 && other.CharacterId > 0 && !ReferenceEquals(other, entry) && !seen.Contains(other) && !HidesTwin(entry, other))
                        far.Add((other, PeerOf(other)));
                }
            }
        }
        // testing.chatRates: a shout without a place of the town's takes a token of the connection and of its scene (ChatRateLimiter); off:
        // nothing.
        if (!town && ChatRateLimiter.Active && ChatRateLimiter.Dropped(connectionId, ChatRateLimiter.ChatKind.Shout, speaker.SceneKey)) return new TownReach(0, 0, true) { Dropped = true };
        if (hears is not null)
        {
            near = [.. near.Where(item => hears(speaker, item.Peer))];
            far = [.. far.Where(item => hears(speaker, item.Peer))];
        }
        if (near.Count == 0 && far.Count == 0)
            return new TownReach(0, 0, !town);
        var (nearPackets, farPackets) = build(speaker);
        var nearCount = near.Count > 0 && nearPackets.Count > 0 ? near.Count : 0;
        var farCount = far.Count > 0 && farPackets.Count > 0 ? far.Count : 0;
        if (nearCount > 0)
            Push([.. near.Select(item => item.Entry)], nearPackets, $"{what} to {nearCount} peer(s)");
        if (farCount > 0)
            Push([.. far.Select(item => item.Entry)], farPackets, $"town {what} to {farCount} peer(s)");
        return new TownReach(nearCount, farCount, !town);
    }

    /// <summary>
    /// The bounds of a town-wide shout, under <see cref="Gate"/>: the connection's allowance and the town's count in the current second.
    /// </summary>
    private static bool AdmitTownShout(Entry entry, long now)
    {
        const long full = (long)TownShoutsAtOnce * TownShoutMilliseconds;
        if (!entry.ShoutStarted)
        {
            entry.ShoutStarted = true;
            entry.ShoutUnits = full;
        }
        else
        {
            var elapsed = Math.Max(0, now - entry.ShoutStamp);
            entry.ShoutUnits = Math.Min(full, entry.ShoutUnits + elapsed);
        }
        entry.ShoutStamp = now;
        var second = Math.DivRem(now, 1000L, out var rest) - (rest < 0 ? 1 : 0);
        if (second != _townShoutSecond)
        {
            _townShoutSecond = second;
            _townShoutCount = 0;
        }
        if (entry.ShoutUnits < TownShoutMilliseconds || _townShoutCount >= TownShoutsPerSecond)
            return false;
        entry.ShoutUnits -= TownShoutMilliseconds;
        _townShoutCount++;
        return true;
    }

    private static ChatPeer PeerOf(Entry entry) =>
        new(entry.Session.ConnectionId, entry.EntityId, entry.SceneKey, entry.AccountId, entry.CharacterId);
}
