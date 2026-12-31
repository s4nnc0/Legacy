using System.Collections.Concurrent;

namespace Legacy.Server.Game;

/// <summary>The state each row of the friend list shows (040C, <see cref="FriendsWire.Row.Status"/>), worked out at each 040C.</summary>
internal static class FriendPresence
{
    /// <summary>Results (scene type 0x1D, scene-routes "native-battle-results").</summary>
    public const int ResultsSceneKey = 0x0003021D;

    // Character → when its last Game connection ended for a battle (FriendRequests.Clock).
    private static readonly ConcurrentDictionary<int, long> AwayInBattle = new();

    /// <summary>The state shown for a friend whose newest open Game connection is in <paramref name="sceneKey"/>.</summary>
    public static byte OfScene(int sceneKey) => sceneKey switch
    {
        CampaignRoomProtocol.RoomSceneKey or CampaignCouncilProtocol.CouncilSceneKey => FriendsWire.Preparing,
        ResultsSceneKey => FriendsWire.InAction,
        _ => FriendsWire.Town,
    };

    /// <summary>
    /// A Game connection of the character ended: for a battle the character is away in it until its next connection or the grace ends;
    /// otherwise its mark goes.
    /// </summary>
    public static void Ended(int characterId, bool battle)
    {
        if (characterId <= 0)
            return;
        var now = FriendRequests.Clock();
        if (battle)
            AwayInBattle[characterId] = now;
        else
            AwayInBattle.TryRemove(characterId, out _);
        var grace = (long)PartyRegistry.BattleGrace.TotalMilliseconds;
        foreach (var (id, at) in AwayInBattle)
            if (now - at >= grace)
                AwayInBattle.TryRemove(KeyValuePair.Create(id, at));
    }

    /// <summary>The state of each asked character: its newest open Game connection's scene, else away in a battle, else absent.</summary>
    public static Dictionary<int, byte> Of(IEnumerable<int> characterIds)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        var wanted = characterIds.Where(id => id > 0).ToHashSet();
        var states = new Dictionary<int, byte>(wanted.Count);
        if (wanted.Count == 0)
            return states;
        var scenes = ScenePresence.ScenesOfCharacters(wanted);
        var now = FriendRequests.Clock();
        var grace = (long)PartyRegistry.BattleGrace.TotalMilliseconds;
        foreach (var id in wanted)
            states[id] = scenes.TryGetValue(id, out var scene) ? OfScene(scene)
                : AwayInBattle.TryGetValue(id, out var at) && now - at < grace ? FriendsWire.InBattle
                : FriendsWire.Absent;
        return states;
    }

    /// <summary>
    /// testing.communicationSettings retail, for the rows of 040C only: a friend in a town that set itself Away is 3 "In action".
    /// </summary>
    public static void ShowAway(Dictionary<int, byte> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        foreach (var id in states.Keys.ToArray())
            if (states[id] == FriendsWire.Town && CommunicationSettings.IsAway(id))
                states[id] = FriendsWire.InAction;
    }

    /// <summary>How many characters are away in a battle now: marked, within the grace, without an open Game connection.</summary>
    public static int AwayNow()
    {
        if (AwayInBattle.IsEmpty)
            return 0;
        var now = FriendRequests.Clock();
        var grace = (long)PartyRegistry.BattleGrace.TotalMilliseconds;
        var marked = AwayInBattle.Where(mark => now - mark.Value < grace).Select(mark => mark.Key).ToHashSet();
        if (marked.Count > 0)
            marked.ExceptWith(ScenePresence.ScenesOfCharacters(marked).Keys);
        return marked.Count;
    }

    /// <summary>How many characters are marked away in a battle.</summary>
    internal static int Marked => AwayInBattle.Count;

    /// <summary>Forgets every mark.</summary>
    internal static void Reset() => AwayInBattle.Clear();
}
