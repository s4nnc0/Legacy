using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>What the matches of the Battle process send to the town (<see cref="LinkMatchSend"/> on the link server).</summary>
internal interface IBattleMatchSends
{
    /// <summary>This Battle process (Created names it; ReturnedToGame of another Battle process is stale).</summary>
    Guid BattleEpoch { get; }

    LinkEnqueue RetireSource(RetireSourceMessage message, TimeSpan lifetime);

    LinkEnqueue MatchFinished(MatchFinishedMessage message, Guid? storageIdentity, TimeSpan armsOnlyLifetime);

    LinkEnqueue MatchClosed(MatchClosedMessage message, TimeSpan lifetime);
}

/// <summary>The sends of a live link server.</summary>
internal sealed class LinkServerMatchSends(LinkServer server) : IBattleMatchSends
{
    public Guid BattleEpoch => server.Self.Epoch;

    public LinkEnqueue RetireSource(RetireSourceMessage message, TimeSpan lifetime) =>
        LinkMatchSend.RetireSource(server, message, lifetime);

    public LinkEnqueue MatchFinished(MatchFinishedMessage message, Guid? storageIdentity, TimeSpan armsOnlyLifetime) =>
        LinkMatchSend.MatchFinished(server, message, storageIdentity, armsOnlyLifetime);

    public LinkEnqueue MatchClosed(MatchClosedMessage message, TimeSpan lifetime) =>
        LinkMatchSend.MatchClosed(server, message, lifetime);
}

/// <summary>The times of a match of the Battle process (<see cref="BattleProcessLinkOptions"/>).</summary>
internal sealed record BattleMatchTimes(TimeSpan SettleCap, TimeSpan DurableCap, TimeSpan ReturnCap, TimeSpan SeatLinger,
    TimeSpan StandInLife, TimeSpan SettleGrace, TimeSpan CloseGrace, TimeSpan ClosedLife, int MaxMatches)
{
    public static readonly TimeSpan DefaultStandInLife =
        TimeSpan.FromSeconds(FirstBattleWireCodec.HandoffLifetimeSeconds) + ArenaMatch.ConnectWindow;

    public static BattleMatchTimes Of(BattleProcessLinkOptions link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new BattleMatchTimes(TimeSpan.FromSeconds(link.SettleCapSeconds), TimeSpan.FromSeconds(link.DurableCapSeconds),
            TimeSpan.FromSeconds(link.ReturnCapSeconds), TimeSpan.FromSeconds(link.SeatLingerSeconds), DefaultStandInLife,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(80), link.MaxRemoteMatches);
    }
}
