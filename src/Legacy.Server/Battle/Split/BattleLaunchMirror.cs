namespace Legacy.Server.Game;

/// <summary>The Battle process's copy of a launch (battleProcess: separate).</summary>
public static partial class ArenaProtocol
{
    /// <summary>The players of a match of the Battle process: (surrogate connection, account, character) per seat.</summary>
    internal static void MirrorLaunchForBattleProcess(int roomId, long generation, (long Connection, int Account, int Character)[] players)
    {
        ArgumentNullException.ThrowIfNull(players);
        Launched[(roomId, generation)] = players;
    }

    /// <summary>The copy goes (only the one given: a newer launch of the same key stays).</summary>
    internal static bool ForgetMirroredLaunch(int roomId, long generation, (long Connection, int Account, int Character)[] players) =>
        Launched.TryRemove(new KeyValuePair<(int Room, long Generation), (long Connection, int Account, int Character)[]>(
            (roomId, generation), players));
}
