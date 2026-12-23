using System.Net;
using System.Runtime.ExceptionServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The town's half of the Campaign battles placed in the Battle process (<see cref="BattleProcessPveTestingRule.Separate"/>).
/// </summary>
public static class PveSplit
{
    private static PveGameLink? _current;

    /// <summary>The town's Campaign link under separate; null under inProcess.</summary>
    internal static PveGameLink? Current => Volatile.Read(ref _current);

    /// <summary>Under battleProcessPve separate, right after the match half started on the link client.</summary>
    internal static void Install(LinkClient client, ServerOptions options, GameConnectionRegistry connections, GameReturnRegistry returns,
        BattleHandoffRegistry handoffs, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Testing.BattleProcessPve != BattleProcessPveTestingRule.Separate)
            return;
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(returns);
        ArgumentNullException.ThrowIfNull(handoffs);
        PveRules.Check(options.Testing, town: true);
        var gateway = repository as PersistenceGateway;
        if (gateway?.Journal is null)
            throw new InvalidDataException("testing.persistence: the town's storage keeps no result journal under testing.battleProcessPve " +
                "separate (a Campaign battle of the Battle process is recorded by the town process that launched it, once); the storage " +
                $"is {repository?.GetType().Name ?? "none"}.");
        var settings = PveGameSettings.Of(options.Testing.BattleProcessLink);
        var town = new BattlePresentation(IPAddress.Parse(options.LoginPresentation.AdvertisedGameAddress), checked((ushort)options.Battle.Port));
        var link = new PveGameLink(client, settings, connections, returns, handoffs, town, gateway.RecordCampaignResult, GameSplit.Current,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Compose(client, GameSplit.Current, link);
        Use(link);
        ConsoleLog.Info($"Battle process (town): Campaign battles are placed in the Battle process on port {settings.PublicPort} while the " +
            "link is in mode Place and healthy (decided at the end of the 10-second countdown: SoloCreated by then, else the battle " +
            $"starts in the town on port {town.Port}); a placed player's Game connection is closed by the town {settings.RetireCapSeconds} s " +
            "after the decision at the latest.");
    }

    /// <summary>
    /// The routes both halves share on one link client: RetireSource asks the solos first, then the matches (a decision of the match half's
    /// 0xB cap is answered again).
    /// </summary>
    internal static void Compose(LinkClient client, GameMatchLink? matches, PveGameLink solos)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(solos);
        LinkMatchRoutes.Install(client, LinkPveRoutes.WithSolos(matches is null ? new NoMatches() : new MatchesWithCap(matches), solos));
        var welcomed = client.Welcomed;
        client.Welcomed = (epoch, live) => Both(() => welcomed?.Invoke(epoch, live), () => solos.Reconcile(epoch, live));
        var tick = client.RetireTick;
        client.RetireTick = () => Both(() => tick?.Invoke(), solos.Tick);
    }

    private static void Both(Action first, Action second)
    {
        Exception? failure = null;
        try
        {
            first();
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        try
        {
            second();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }
        if (failure is not null)
            ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>Makes <paramref name="link"/> the town's Campaign link (null: none), ending the one before it.</summary>
    internal static void Use(PveGameLink? link)
    {
        var before = Interlocked.Exchange(ref _current, link);
        if (!ReferenceEquals(before, link))
            before?.Dispose();
    }

    /// <summary>Back to inProcess: no Campaign link.</summary>
    internal static void Reset() => Use(null);

    /// <summary>The match half's link, with the answers its 0xB cap kept given again to a RetireSource that comes later.</summary>
    private sealed class MatchesWithCap(GameMatchLink matches) : IGameMatchLink
    {
        public void Created(CreatedMessage message) => matches.Created(message);
        public void Refused(RefusedMessage message) => matches.Refused(message);

        public RetiredMessage RetireSource(RetireSourceMessage message) =>
            matches.Routes.Retired.TryGet(LinkMatchKeys.Retire(message.GameEpoch, message.SourceConnectionId, message.Generation), out var kept)
                ? kept
                : matches.RetireSource(message);

        public bool[] Arm(MatchFinishedMessage message) => matches.Arm(message);
        public void Submit(MatchFinishedMessage message, Action<string> durable) => matches.Submit(message, durable);
        public void MatchClosed(MatchClosedMessage message) => matches.MatchClosed(message);
    }

    /// <summary>No match half: a RetireSource that is no solo's names a connection the town does not wait for (gone).</summary>
    private sealed class NoMatches : IGameMatchLink
    {
        public void Created(CreatedMessage message) { }
        public void Refused(RefusedMessage message) { }

        public RetiredMessage RetireSource(RetireSourceMessage message) =>
            new(message.GameEpoch, message.SourceConnectionId, message.Generation, true, LinkWords.Gone);

        public bool[] Arm(MatchFinishedMessage message) => new bool[message.Arms?.Length ?? 0];
        public void Submit(MatchFinishedMessage message, Action<string> durable) { }
        public void MatchClosed(MatchClosedMessage message) { }
    }
}

/// <summary>The hook of the 080A confirm of a Campaign room.</summary>
public static class PveLaunch
{
    /// <summary>True with the answer when the town's Campaign half took the confirm (the battle may go to the Battle process).</summary>
    public static bool TryCampaign(GameSessionContext session, Domain.Character character, CampaignRoomProtocol.Room room,
        CampaignBattlePlan plan, int sequence, int handle, IGameRepository repository, out GameProtocolResult result)
    {
        if (PveSplit.Current is not { } solos)
        {
            result = GameProtocolResult.None;
            return false;
        }
        return solos.TryLaunch(session, character, room, plan, sequence, handle, repository, out result);
    }
}
