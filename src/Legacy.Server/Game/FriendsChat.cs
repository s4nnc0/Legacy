using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The chat lines under the block list (<see cref="Friends.Blocks"/>).</summary>
public static class FriendsChat
{
    /// <summary>The lines of block tests the storage did not answer: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>
    /// The town's say or shout of <paramref name="session"/>: <see cref="ScenePresence.RelayAmong"/> with the listeners that have no block
    /// with the speaker.
    /// </summary>
    internal static int Relay(GameSessionContext session, Func<ScenePresence.ChatPeer, IReadOnlyList<byte[]>> build, string what,
        IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(repository);
        var speaker = new FriendKey(session.AccountId, session.CharacterId);
        return ScenePresence.RelayAmong(session.ConnectionId,
            (_, listener) => !Blocked(repository, speaker, new FriendKey(listener.AccountId, listener.CharacterId), session.ConnectionId),
            build, what);
    }

    /// <summary>Whether a block stands between the two characters, in either direction; false when the storage cannot be read.</summary>
    internal static bool Blocked(IGameRepository repository, FriendKey speaker, FriendKey other, long connectionId)
    {
        ArgumentNullException.ThrowIfNull(repository);
        try
        {
            return FriendBlocks.IsBlockedEither(repository, speaker, other);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (Lines.Admit($"friends: Game[{connectionId}] the blocks of a chat line are not read ({exception.GetType().Name}); the line is not filtered.") is { } admitted)
                ConsoleLog.Warning(admitted);
            return false;
        }
    }

    internal static bool TellBlocked(GameSessionContext session, ScenePresence.ChatPeer target, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Blocked(repository, new FriendKey(session.AccountId, session.CharacterId), new FriendKey(target.AccountId, target.CharacterId), session.ConnectionId))
            return false;
        ConsoleLog.Info($"friends: Game[{session.ConnectionId}] tell to Game[{target.ConnectionId}] blocked; 6A08 kind 2.");
        return true;
    }
}
