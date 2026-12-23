namespace Legacy.Server.Game;

public static partial class ScenePresence
{
    /// <summary>
    /// The newest open Game connection of each asked character (<see cref="Guild"/>'s frames to its members), read under one hold of the
    /// lock; bounded by the asked ids.
    /// </summary>
    internal static Dictionary<int, long> ConnectionsOfCharacters(IReadOnlySet<int> characterIds)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        var found = new Dictionary<int, long>(characterIds.Count);
        lock (Gate)
        {
            foreach (var entry in Entries.Values)
            {
                if (entry.CharacterId <= 0 || !characterIds.Contains(entry.CharacterId))
                    continue;
                var connection = entry.Session.ConnectionId;
                if (!found.TryGetValue(entry.CharacterId, out var seen) || seen < connection)
                    found[entry.CharacterId] = connection;
            }
        }
        return found;
    }

    /// <summary>Whether the bodies of two connections stand in one Generic scene.</summary>
    internal static bool InOneScene(long first, long second)
    {
        lock (Gate)
            return Entries.TryGetValue(first, out var one) && Entries.TryGetValue(second, out var other) &&
                one.SceneKey != 0 && one.SceneKey == other.SceneKey;
    }
}
