namespace Legacy.Server.Game;

/// <summary>The end of a Game connection in the party, in order.</summary>
public static partial class Party
{
    internal static void Ended(GameSessionContext session, bool otherConnection, bool battle)
    {
        ArgumentNullException.ThrowIfNull(session);
        PartyRegistry.EnsureTimer();
        if (!battle && !otherConnection)
        {
            Closed(session);
            return;
        }
        PartyDelivery.Forget(session.ConnectionId);
        var (invites, away) = PartyRegistry.Away(session.ConnectionId, session.CharacterId, battle);
        if (invites > 0 || away)
            Note($"party: Game[{session.ConnectionId}] closed {(battle ? "for a battle" : "with another connection of its character")} " +
                 $"({invites} invitation(s) ended{(away ? ", its member away" : "")}).");
    }

    /// <summary>The line of a member bound again by the first 03:01 of a connection (outside the registry's lock).</summary>
    internal static void Returned(long connection, int told) =>
        Note($"party: Game[{connection}] is back in its party (6B0B to {told} member(s)).");
}
