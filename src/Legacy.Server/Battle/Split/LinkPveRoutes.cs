using System.Text.Json;

namespace Legacy.Server.Battle.Split;

/// <summary>What the town does with the solo messages.</summary>
public interface IGamePveLink
{
    void Created(SoloCreatedMessage message);

    void Refused(RefusedMessage message);

    RetiredMessage? RetireSource(RetireSourceMessage message);

    bool Arm(SoloFinishedMessage message);

    void Front(SoloFinishedMessage message);

    void Submit(SoloFinishedMessage message, Action<string> durable);

    /// <summary>
    /// testing.spirits campaign: the Spirit the town itself computes for that battle, the only item it takes over the link (0: none, every
    /// reward is refused).
    /// </summary>
    ushort SpiritOf(SoloFinishedMessage message) => 0;

    /// <summary>The battle left the Battle process; what the town kept for it goes.</summary>
    void Closed(SoloClosedMessage message);
}

/// <summary>What the Battle process does with the solo messages.</summary>
public interface IBattlePveLink
{
    LinkSoloAnswer CreateSolo(CreateSoloMessage message, Guid? townStorage);

    /// <summary>The town no longer sends the player (an unknown launch is no error; a battle already joined goes on).</summary>
    void Revoke(SoloRevokeMessage message);

    bool Retired(RetiredMessage message);

    void Armed(SoloArmedMessage message);

    void Durable(SoloDurableMessage message);

    /// <summary>The Battle connection of that battle closes.</summary>
    void Returned(SoloReturnedMessage message);

    /// <summary>The solo battles alive here, for Welcome (at most maxRemoteSolos entries, kind "solo").</summary>
    IReadOnlyList<LiveEntry> Live();
}

/// <summary>The answer to a CreateSolo: one of the two.</summary>
public sealed record LinkSoloAnswer(SoloCreatedMessage? Created, RefusedMessage? Refused)
{
    public static LinkSoloAnswer Of(SoloCreatedMessage created) => new(created ?? throw new ArgumentNullException(nameof(created)), null);

    public static LinkSoloAnswer Refuse(Guid launchId, string reason) => new(null, new RefusedMessage(launchId, reason));
}

/// <summary>The routes of the solo messages on both ends.</summary>
public static class LinkPveRoutes
{
    public static readonly TimeSpan AnswerLife = LinkMatchRoutes.AnswerLife;
    public const int CreatedCapacity = 4096, ArmedCapacity = 1024;

    /// <summary>Every solo message.</summary>
    public static IReadOnlyList<LinkRouteContract> Contract { get; } =
    [
        new(LinkType.CreateSolo, typeof(CreateSoloMessage), ServerRole.Game, "at most once (TrySend), deadline DeadlineTick",
            "LaunchId", "SoloCreated or SoloRefused", "SoloRefused{invalid|error}"),
        new(LinkType.SoloCreated, typeof(SoloCreatedMessage), ServerRole.Battle, "answer", "LaunchId", "-", "-"),
        new(LinkType.SoloRefused, typeof(RefusedMessage), ServerRole.Battle, "answer", "Id", "-", "-"),
        new(LinkType.SoloRevoke, typeof(SoloRevokeMessage), ServerRole.Game, "outbox", "LaunchId", "Ack", "Ack"),
        new(LinkType.SoloFinished, typeof(SoloFinishedMessage), ServerRole.Battle, "outbox and spill (replay: without Arm)",
            "LaunchId", "SoloArmed and SoloDurable",
            "SoloArmed{error} for an arming that throws; SoloDurable{refused} for a reward; nothing for a storage hand-over that throws (sent again)"),
        new(LinkType.SoloArmed, typeof(SoloArmedMessage), ServerRole.Game, "answer", "LaunchId", "-", "-"),
        new(LinkType.SoloDurable, typeof(SoloDurableMessage), ServerRole.Game, "answer", "LaunchId", "-", "-"),
        new(LinkType.SoloReturned, typeof(SoloReturnedMessage), ServerRole.Game, "outbox", "LaunchId", "Ack", "Ack"),
        new(LinkType.SoloClosed, typeof(SoloClosedMessage), ServerRole.Battle, "outbox", "LaunchId", "Ack", "Ack"),
    ];

    /// <summary>The town's routes; the returned cache holds the kept armings.</summary>
    internal static GamePveRoutes Install(LinkClient client, IGamePveLink town)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(town);
        var routes = new GamePveRoutes();
        var pve = LinkPveJsonContext.Default;
        client.Route(LinkType.SoloCreated, inbound => town.Created(inbound.Read(pve.SoloCreatedMessage)));
        client.Route(LinkType.SoloRefused, inbound => town.Refused(inbound.Read(LinkJsonContext.Default.RefusedMessage)));
        client.Route(LinkType.SoloFinished, inbound =>
        {
            var message = inbound.Read(pve.SoloFinishedMessage);
            var key = LinkPveKeys.Launch(message.LaunchId);
            if (!routes.Armed.TryGet(key, out var armed))
            {
                armed = Arm(client, town, message);
                routes.Armed.Set(key, armed);
            }
            inbound.Reply(LinkType.SoloArmed, armed, pve.SoloArmedMessage);
            var id = message.LaunchId;
            if (!Takes(town, message) || message.Entry is null)
            {
                inbound.Reply(LinkType.SoloDurable, new SoloDurableMessage(id, LinkWords.Refused), pve.SoloDurableMessage);
                return;
            }
            town.Submit(message, outcome =>
                client.TrySend(LinkType.SoloDurable, new SoloDurableMessage(id, outcome), LinkPveJsonContext.Default.SoloDurableMessage));
        });
        client.Route(LinkType.SoloClosed, inbound =>
        {
            var message = inbound.Read(pve.SoloClosedMessage);
            try
            {
                town.Closed(message);
            }
            finally
            {
                inbound.Ack(LinkPveKeys.Launch(message.LaunchId));
            }
        });
        return routes;
    }

    /// <summary>
    /// Whether the town takes the reward of a battle: the empty one, or under testing.spirits campaign exactly one Spirit, the one the town
    /// computes itself (<see cref="IGamePveLink.SpiritOf"/>).
    /// </summary>
    private static bool Takes(IGamePveLink town, SoloFinishedMessage message) =>
        LinkPveLimits.NoReward(message.Rewards) || SpiritCampaign.Accepts(message.Rewards, town.SpiritOf(message));

    /// <summary>
    /// The arming answer of one SoloFinished, made once per battle: a reward → error (nothing of the battle is applied: no arming, no
    /// front, no record).
    /// </summary>
    private static SoloArmedMessage Arm(LinkClient client, IGamePveLink town, SoloFinishedMessage message)
    {
        if (!Takes(town, message))
        {
            client.Counters.CountFault();
            client.Lines.Error("solo-reward", $"Battle link (town): Campaign battle {message.LaunchId} of character " +
                $"{message.Result?.CharacterId} ends with a reward (gold {message.Rewards?.Gold}, Legacy Points " +
                $"{message.Rewards?.LegacyPoints}, {message.Rewards?.Items?.Length} item(s), exp {message.Rewards?.Exp}); " +
                (SpiritCampaign.On ? $"the town takes only the Spirit it computes itself (item " +
                    $"{message.Rewards?.Items?.FirstOrDefault()?.ItemId} x {message.Rewards?.Items?.FirstOrDefault()?.Count} named, {town.SpiritOf(message)} computed)" : "rewards are not applied yet") + ", so nothing of this battle is applied.");
            return new SoloArmedMessage(message.LaunchId, LinkWords.ArmError, false);
        }
        if (LinkPveLimits.CheckFinished(message) is { } problem)
        {
            client.Counters.CountFault();
            client.Lines.Warn("solo-invalid", $"Battle link (town): Campaign battle {message.LaunchId} arms nothing: {problem}.");
            return new SoloArmedMessage(message.LaunchId, LinkWords.ArmError, false);
        }
        if (message.Replay)
            return new SoloArmedMessage(message.LaunchId, LinkWords.Replay, false);
        var late = Environment.TickCount64 >= message.ArmByTick;
        var armed = false;
        string outcome;
        if (late)
        {
            client.Lines.Warn("solo-late", $"Battle link (town): Campaign battle {message.LaunchId} ended past its arming deadline; " +
                "late result: record and front only.");
            outcome = LinkWords.ArmLate;
        }
        else
        {
            try
            {
                armed = town.Arm(message);
                outcome = LinkWords.Armed;
            }
            catch (Exception exception)
            {
                client.Counters.CountFault();
                client.Lines.Warn("solo-arm", $"Battle link (town): the arming of Campaign battle {message.LaunchId} failed " +
                    $"({LinkLines.Describe(exception)}); nothing counts as armed.");
                outcome = LinkWords.ArmError;
            }
        }
        try
        {
            town.Front(message);
        }
        catch (Exception exception)
        {
            client.Counters.CountFault();
            client.Lines.Warn("solo-front", $"Battle link (town): the front of Campaign battle {message.LaunchId} was not recorded " +
                $"({LinkLines.Describe(exception)}).");
        }
        return new SoloArmedMessage(message.LaunchId, outcome, armed);
    }

    /// <summary>The Battle process's routes; the returned cache holds the answers to CreateSolo.</summary>
    internal static BattlePveRoutes Install(LinkServer server, IBattlePveLink battle)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(battle);
        var routes = new BattlePveRoutes();
        var pve = LinkPveJsonContext.Default;
        server.Route(LinkType.CreateSolo, inbound =>
        {
            var message = inbound.Read(pve.CreateSoloMessage);
            if (!routes.Created.TryGet(message.LaunchId, out var answer))
            {
                answer = Create(server, battle, inbound, message);
                routes.Created.Set(message.LaunchId, answer);
            }
            Answer(inbound, answer);
        }, (inbound, exception) =>
        {
            var id = Guid.Empty;
            try
            {
                id = inbound.Read(pve.CreateSoloMessage).LaunchId;
            }
            catch (Exception unreadable) when (unreadable is JsonException or NotSupportedException or ArgumentException or InvalidDataException)
            {
            }
            var answer = LinkSoloAnswer.Refuse(id, exception is ArgumentException or InvalidDataException or JsonException or FormatException
                ? LinkWords.Invalid
                : LinkWords.Error);
            if (id != Guid.Empty)
                routes.Created.Set(id, answer);
            Answer(inbound, answer);
        });
        server.Route(LinkType.SoloRevoke, inbound =>
        {
            var message = inbound.Read(pve.SoloRevokeMessage);
            try
            {
                battle.Revoke(message);
            }
            finally
            {
                inbound.Ack(LinkPveKeys.Launch(message.LaunchId));
            }
        });
        server.Route(LinkType.SoloArmed, inbound =>
        {
            var message = inbound.Read(pve.SoloArmedMessage);
            try
            {
                battle.Armed(message);
            }
            finally
            {
                inbound.Confirm(LinkType.SoloFinished, LinkPveKeys.Launch(message.LaunchId), LinkConfirm.Armed);
            }
        });
        server.Route(LinkType.SoloDurable, inbound =>
        {
            var message = inbound.Read(pve.SoloDurableMessage);
            try
            {
                battle.Durable(message);
            }
            finally
            {
                var key = LinkPveKeys.Launch(message.LaunchId);
                if (message.Outcome == LinkWords.Refused)
                    server.Settle(LinkType.SoloFinished, key);
                else
                    inbound.Confirm(LinkType.SoloFinished, key, LinkConfirm.Durable);
            }
        });
        server.Route(LinkType.SoloReturned, inbound =>
        {
            var message = inbound.Read(pve.SoloReturnedMessage);
            try
            {
                battle.Returned(message);
            }
            finally
            {
                inbound.Ack(LinkPveKeys.Launch(message.LaunchId));
            }
        });
        return routes;
    }

    /// <summary>The answer to a CreateSolo not answered before.</summary>
    private static LinkSoloAnswer Create(LinkServer server, IBattlePveLink battle, LinkInbound inbound, CreateSoloMessage message)
    {
        if (LinkPveLimits.Check(message) is { } problem)
        {
            server.Lines.Warn("solo-create-invalid", $"Battle link: CreateSolo {message.LaunchId} refused: {problem}.");
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.Invalid);
        }
        if (message.GameEpoch != inbound.PeerEpoch)
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.Invalid);
        if (Environment.TickCount64 > message.DeadlineTick)
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.Late);
        if (server.Session is not { Mode: LinkMode.Place })
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.ModeNotPlace);
        if (server.Health() is not { Accepting: true, Wedged: false })
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.NotAccepting);
        var answer = battle.CreateSolo(message, inbound.PeerStorageIdentity)
            ?? throw new InvalidOperationException("CreateSolo gave no answer.");
        if (answer is { Created: { } created, Refused: null })
        {
            if (created.LaunchId != message.LaunchId || created.BattleEpoch != server.Self.Epoch ||
                created.Generation != message.Lease.Admission.Generation)
                throw new InvalidOperationException("SoloCreated names another launch, Battle process or generation.");
            return answer;
        }
        if (answer is { Created: null, Refused: { } refused } && refused.Id == message.LaunchId &&
            LinkMatchLimits.CheckWord(refused.Reason, "Reason") is null)
            return answer;
        throw new InvalidOperationException("CreateSolo answered neither SoloCreated nor SoloRefused for this launch.");
    }

    private static void Answer(LinkInbound inbound, LinkSoloAnswer answer)
    {
        if (answer.Created is { } created)
            inbound.Reply(LinkType.SoloCreated, created, LinkPveJsonContext.Default.SoloCreatedMessage);
        else
            inbound.Reply(LinkType.SoloRefused, answer.Refused!, LinkJsonContext.Default.RefusedMessage);
    }

    /// <summary>
    /// The town's match link with the solos' RetireSource first: the link passed to
    /// <see cref="LinkMatchRoutes.Install(LinkClient, IGameMatchLink)"/> when both run.
    /// </summary>
    public static IGameMatchLink WithSolos(IGameMatchLink matches, IGamePveLink solos) => new GameBoth(matches, solos);

    /// <summary>
    /// The Battle process's match link with the solos' Retired first and both lists of live battles: the link passed to
    /// <see cref="LinkMatchRoutes.Install(LinkServer, IBattleMatchLink)"/> and whose Live Welcome reads.
    /// </summary>
    public static IBattleMatchLink WithSolos(IBattleMatchLink matches, IBattlePveLink solos) => new BattleBoth(matches, solos);

    private sealed class GameBoth(IGameMatchLink matches, IGamePveLink solos) : IGameMatchLink
    {
        private readonly IGameMatchLink _matches = matches ?? throw new ArgumentNullException(nameof(matches));
        private readonly IGamePveLink _solos = solos ?? throw new ArgumentNullException(nameof(solos));

        public void Created(CreatedMessage message) => _matches.Created(message);
        public void Refused(RefusedMessage message) => _matches.Refused(message);
        public RetiredMessage RetireSource(RetireSourceMessage message) => _solos.RetireSource(message) ?? _matches.RetireSource(message);
        public bool[] Arm(MatchFinishedMessage message) => _matches.Arm(message);
        public void Submit(MatchFinishedMessage message, Action<string> durable) => _matches.Submit(message, durable);
        public void MatchClosed(MatchClosedMessage message) => _matches.MatchClosed(message);
    }

    private sealed class BattleBoth(IBattleMatchLink matches, IBattlePveLink solos) : IBattleMatchLink
    {
        private readonly IBattleMatchLink _matches = matches ?? throw new ArgumentNullException(nameof(matches));
        private readonly IBattlePveLink _solos = solos ?? throw new ArgumentNullException(nameof(solos));

        public LinkCreateAnswer CreateMatch(CreateMatchMessage message, Guid? townStorage) => _matches.CreateMatch(message, townStorage);
        public void Revoke(RevokeMessage message) => _matches.Revoke(message);
        public void SourceClosed(SourceClosedMessage message) => _matches.SourceClosed(message);

        public void Retired(RetiredMessage message)
        {
            if (!_solos.Retired(message))
                _matches.Retired(message);
        }

        public void Armed(ArmedMessage message) => _matches.Armed(message);
        public void Durable(DurableMessage message) => _matches.Durable(message);
        public void ReturnedToGame(ReturnedToGameMessage message) => _matches.ReturnedToGame(message);
        public IReadOnlyList<LiveEntry> Live() => [.. _matches.Live(), .. _solos.Live()];
    }
}

/// <summary>The answers the town keeps: SoloArmed by launch.</summary>
internal sealed class GamePveRoutes
{
    public LinkTtlCache<string, SoloArmedMessage> Armed { get; } = new(LinkPveRoutes.AnswerLife, LinkPveRoutes.ArmedCapacity);
}

/// <summary>The answers the Battle process keeps: SoloCreated or SoloRefused by launch.</summary>
internal sealed class BattlePveRoutes
{
    public LinkTtlCache<Guid, LinkSoloAnswer> Created { get; } = new(LinkPveRoutes.AnswerLife, LinkPveRoutes.CreatedCapacity);
}

/// <summary>The sends of the solo messages, each with its delivery and key from <see cref="LinkPveRoutes.Contract"/>.</summary>
public static class LinkPveSend
{
    internal static bool CreateSolo(LinkClient client, CreateSoloMessage message, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(client);
        problem = LinkPveLimits.Check(message);
        if (problem is null && !LinkPveLimits.Fits(message, LinkPveJsonContext.Default.CreateSoloMessage))
            problem = $"the request is above {LinkPveLimits.MessageBytes} B";
        return problem is null && client.TrySend(LinkType.CreateSolo, message, LinkPveJsonContext.Default.CreateSoloMessage);
    }

    /// <summary>Town: until acknowledged or until <paramref name="lifetime"/> ends.</summary>
    internal static LinkEnqueue Revoke(LinkClient client, SoloRevokeMessage message, TimeSpan lifetime) =>
        client.TryEnqueue(LinkType.SoloRevoke, LinkPveKeys.Launch(message.LaunchId), message, LinkPveJsonContext.Default.SoloRevokeMessage,
            LinkConfirm.Ack, lifetime);

    /// <summary>Town: until acknowledged or until <paramref name="lifetime"/> ends (at least returnCapSeconds).</summary>
    internal static LinkEnqueue Returned(LinkClient client, SoloReturnedMessage message, TimeSpan lifetime) =>
        client.TryEnqueue(LinkType.SoloReturned, LinkPveKeys.Launch(message.LaunchId), message,
            LinkPveJsonContext.Default.SoloReturnedMessage, LinkConfirm.Ack, lifetime);

    internal static LinkEnqueue SoloFinished(LinkServer server, SoloFinishedMessage message, Guid? storageIdentity)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(message);
        return server.TryEnqueueResult(LinkType.SoloFinished, LinkPveKeys.Launch(message.LaunchId), message,
            message with { Arm = null, Replay = true }, LinkPveJsonContext.Default.SoloFinishedMessage,
            LinkConfirm.Armed | LinkConfirm.Durable, storageIdentity);
    }

    /// <summary>Battle: until acknowledged or until <paramref name="lifetime"/> ends.</summary>
    internal static LinkEnqueue Closed(LinkServer server, SoloClosedMessage message, TimeSpan lifetime) =>
        server.TryEnqueue(LinkType.SoloClosed, LinkPveKeys.Launch(message.LaunchId), message, LinkPveJsonContext.Default.SoloClosedMessage,
            LinkConfirm.Ack, lifetime);
}
