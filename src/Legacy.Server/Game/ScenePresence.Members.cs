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

    /// <summary>
    /// Tells every connection of these characters of its own body (0x100) and every connection that sees one of them in a Generic scene of
    /// that body.
    /// </summary>
    internal static int TellBodies(IReadOnlySet<int> characterIds, Func<int, int, byte[]> build)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        ArgumentNullException.ThrowIfNull(build);
        var seen = new Dictionary<Entry, List<(int Body, int Character)>>();
        void Sees(Entry viewer, int body, int character)
        {
            if (!seen.TryGetValue(viewer, out var bodies))
                seen[viewer] = bodies = [];
            bodies.Add((body, character));
        }
        lock (Gate)
        {
            foreach (var entry in Entries.Values)
            {
                if (entry.CharacterId <= 0 || !characterIds.Contains(entry.CharacterId))
                    continue;
                Sees(entry, GameWireCodec.PlayerEntityId, entry.CharacterId);
                foreach (var viewer in Visible(entry.SceneKey, entry.Session.ConnectionId))
                    Sees(viewer, entry.EntityId, entry.CharacterId);
            }
        }
        foreach (var (viewer, bodies) in seen)
            Push([viewer], [.. bodies.Select(item => build(item.Body, item.Character))], null);
        return seen.Count;
    }

    /// <summary>Whether the bodies of two connections stand in one Generic scene.</summary>
    internal static bool InOneScene(long first, long second)
    {
        lock (Gate)
            return Entries.TryGetValue(first, out var one) && Entries.TryGetValue(second, out var other) &&
                one.SceneKey != 0 && one.SceneKey == other.SceneKey;
    }
}
