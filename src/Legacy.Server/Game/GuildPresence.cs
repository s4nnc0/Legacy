using System.Collections.Concurrent;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>Which members the guild knows as logged in, and the state each roster row shows.</summary>
internal static class GuildPresence
{
    // Members logged in, and when each that is in a battle left for it (GuildRegistry.Clock).
    private static readonly ConcurrentDictionary<int, bool> Known = new();
    private static readonly ConcurrentDictionary<int, long> InBattle = new();

    /// <summary>The member's first town of a connection; true when the others are to be told of its login.</summary>
    public static bool Arrived(int characterId)
    {
        InBattle.TryRemove(characterId, out _);
        return Known.TryAdd(characterId, true);
    }

    /// <summary>The character is no member any longer.</summary>
    public static void Forget(int characterId)
    {
        Known.TryRemove(characterId, out _);
        InBattle.TryRemove(characterId, out _);
    }

    /// <summary>
    /// A Game connection of the member ended; the members the others are to be told of as logged out (this one, or those whose battle's
    /// grace ran out).
    /// </summary>
    public static IReadOnlyList<int> Ended(int characterId, bool otherConnection, bool battle)
    {
        var now = GuildRegistry.Clock();
        List<int>? gone = null;
        if (battle)
        {
            if (Known.ContainsKey(characterId))
                InBattle[characterId] = now;
        }
        else if (!otherConnection)
        {
            InBattle.TryRemove(characterId, out _);
            if (Known.TryRemove(characterId, out _))
                (gone ??= []).Add(characterId);
        }
        foreach (var (id, at) in InBattle)
            // One that is back and still in a scene that is no town has a connection: its end tells.
            if (now - at >= (long)PartyRegistry.BattleGrace.TotalMilliseconds &&
                ScenePresence.ConnectionsOfCharacters(new HashSet<int> { id }).Count == 0 && InBattle.TryRemove(KeyValuePair.Create(id, at)) &&
                Known.TryRemove(id, out _))
                (gone ??= []).Add(id);
        return gone ?? (IReadOnlyList<int>)[];
    }

    /// <summary>
    /// The roster's state of each member: by the scene of its newest open Game connection, else 4 In-Battle or 0 Absent (as the friend
    /// list).
    /// </summary>
    public static Dictionary<int, byte> StatesOf(IReadOnlyList<GuildMember> members)
    {
        var scenes = ScenePresence.ScenesOfCharacters(members.Select(member => member.CharacterId).ToHashSet());
        var now = GuildRegistry.Clock();
        var states = new Dictionary<int, byte>(members.Count);
        foreach (var member in members)
            states[member.CharacterId] = scenes.TryGetValue(member.CharacterId, out var scene) ? FriendPresence.OfScene(scene)
                : InBattle.TryGetValue(member.CharacterId, out var at) && now - at < (long)PartyRegistry.BattleGrace.TotalMilliseconds
                    ? FriendsWire.InBattle
                    : FriendsWire.Absent;
        return states;
    }

    /// <summary>Hook: forgets everyone.</summary>
    internal static void Reset()
    {
        Known.Clear();
        InBattle.Clear();
    }
}
