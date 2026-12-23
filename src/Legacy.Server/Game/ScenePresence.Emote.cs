namespace Legacy.Server.Game;

public static partial class ScenePresence
{
    internal static int RelayQuiet(long connectionId, Func<ChatPeer, ChatPeer, bool>? hears, Func<ChatPeer, byte[]> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        ChatPeer speaker;
        List<(Entry Entry, ChatPeer Peer)> seen;
        lock (Gate)
        {
            if (!Entries.TryGetValue(connectionId, out var entry) || entry.SceneKey == 0)
                return 0;
            speaker = PeerOf(entry);
            seen = [.. Visible(entry.SceneKey, connectionId).Select(other => (other, PeerOf(other)))];
        }
        var listeners = seen.Where(item => hears is null || hears(speaker, item.Peer)).Select(item => item.Entry).ToList();
        if (listeners.Count == 0)
            return 0;
        Push(listeners, [build(speaker)], null);
        return listeners.Count;
    }
}
