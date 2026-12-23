namespace Legacy.Server.Battle.Split;

/// <summary>The Game connections the town's match half tracks (their sockets and cancellations), lent to the Campaign half.</summary>
internal sealed partial class GameMatchLink
{
    /// <summary>Socket.Shutdown of an open Game connection (both ways); false when it is not open here.</summary>
    internal bool ShutdownForSolo(long connection) => Shutdown(connection);

    /// <summary>On the retire thread: the registry's retire of the launch, else the connection's own cancellation.</summary>
    internal void RetireForSolo(BattleAdmission admission) => RetireHere(admission);
}
