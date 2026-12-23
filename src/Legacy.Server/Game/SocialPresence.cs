using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Legacy.Server.Battle;

namespace Legacy.Server.Game;

/// <summary>The friends and party presence of a Game connection: whether its character is online, away in a battle or gone.</summary>
public static class SocialPresence
{
    /// <summary>How long a mark may outlive its connection's FIFO before the registry's timer drops it.</summary>
    public static readonly TimeSpan StaleMark = TimeSpan.FromSeconds(60);

    /// <summary>The mark of a connection that leaves for a battle: its character, the launch's generation and when.</summary>
    internal readonly record struct Mark(int CharacterId, long Generation, long At);

    private static readonly ConcurrentDictionary<long, Mark> Marks = new();

    internal static Action<string, long>? HookProbe { get; set; }

    /// <summary>The end of a connection's friend requests (<see cref="Friends.Closed"/>).</summary>
    internal static Action<GameSessionContext> FriendsClosed { get; set; } = Friends.Closed;

    public static void LeavingForBattle(long connectionId, BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        HookProbe?.Invoke("SocialPresence.LeavingForBattle", connectionId);
        // One entry and nothing else: the in-process retire and the four places of the Battle process mark the same connection once (the
        // first mark stays).
        if (connectionId != 0)
            Marks.TryAdd(connectionId, new Mark(admission.CharacterId, admission.Generation, PartyRegistry.Clock()));
    }

    public static void Closed(GameSessionContext session, bool otherConnection)
    {
        ArgumentNullException.ThrowIfNull(session);
        HookProbe?.Invoke("SocialPresence.Closed", session.ConnectionId);
        // The mark of a battle is taken whatever happens below, so it is never left behind.
        var battle = Marks.TryRemove(session.ConnectionId, out _);
        // Each module in its own try: a fault in one leaves the other's end done; the first fault goes on to the caller.
        Exception? fault = null;
        // testing.friends retail: the friend requests of the connection end on both sides (Friends.Closed).
        if (Friends.On)
        {
            try
            {
                // The friend list's state of the character: away in its battle until its next connection, else no longer online.
                FriendPresence.Ended(session.CharacterId, battle);
                FriendsClosed(session);
            }
            catch (Exception exception)
            {
                fault = exception;
            }
        }
        if (Party.On)
        {
            try
            {
                Party.Ended(session, otherConnection, battle);
            }
            catch (Exception exception)
            {
                fault ??= exception;
            }
        }
        // testing.guild retail: the guild invitations of the connection end on the other side and its member logs out (Guild.Ended).
        if (Guild.On)
        {
            try
            {
                Guild.Ended(session, otherConnection, battle);
            }
            catch (Exception exception)
            {
                fault ??= exception;
            }
        }
        if (fault is not null)
            ExceptionDispatchInfo.Throw(fault);
    }

    /// <summary>Whether the connection is marked as leaving for a battle.</summary>
    internal static bool Marked(long connectionId) => Marks.ContainsKey(connectionId);

    /// <summary>
    /// The registry's timer: a mark older than <see cref="StaleMark"/> whose connection has no party FIFO any longer (its end came before
    /// the mark) is dropped.
    /// </summary>
    internal static int DropStaleMarks(long now)
    {
        var dropped = 0;
        foreach (var (connection, mark) in Marks)
            if (now - mark.At >= (long)StaleMark.TotalMilliseconds && !PartyDelivery.Attached(connection) &&
                Marks.TryRemove(KeyValuePair.Create(connection, mark)))
                dropped++;
        return dropped;
    }
}
