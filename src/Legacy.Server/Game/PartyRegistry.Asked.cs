namespace Legacy.Server.Game;

internal static partial class PartyRegistry
{
    /// <summary>
    /// Whether an open invitation (6B01 sent; no 0602, 0603, 0604, end of a connection or deadline yet) has this connection as its target.
    /// </summary>
    public static bool IsAsked(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByTarget.ContainsKey(connection);
        }
    }

    public static bool IsInviting(long inviter, long target)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByInviter.TryGetValue(inviter, out var invite) && invite.Target.Connection == target;
        }
    }
}
