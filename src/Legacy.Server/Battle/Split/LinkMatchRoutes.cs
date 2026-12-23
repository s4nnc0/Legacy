using System.Text.Json;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>What the town does with the match messages.</summary>
public interface IGameMatchLink
{
    void Created(CreatedMessage message);

    void Refused(RefusedMessage message);

    RetiredMessage RetireSource(RetireSourceMessage message);

    bool[] Arm(MatchFinishedMessage message);

    void Submit(MatchFinishedMessage message, Action<string> durable);

    void MatchClosed(MatchClosedMessage message);
}

/// <summary>What the Battle process does with the match messages.</summary>
public interface IBattleMatchLink
{
    LinkCreateAnswer CreateMatch(CreateMatchMessage message, Guid? townStorage);

    void Revoke(RevokeMessage message);

    void SourceClosed(SourceClosedMessage message);

    void Retired(RetiredMessage message);

    void Armed(ArmedMessage message);

    void Durable(DurableMessage message);

    void ReturnedToGame(ReturnedToGameMessage message);

    /// <summary>The matches alive here, for Welcome (at most maxRemoteMatches + maxRemoteSolos entries).</summary>
    IReadOnlyList<LiveEntry> Live();
}

/// <summary>The answer to a CreateMatch: one of the two.</summary>
public sealed record LinkCreateAnswer(CreatedMessage? Created, RefusedMessage? Refused)
{
    public static LinkCreateAnswer Of(CreatedMessage created) => new(created ?? throw new ArgumentNullException(nameof(created)), null);

    public static LinkCreateAnswer Refuse(Guid matchId, string reason) => new(null, new RefusedMessage(matchId, reason));
}

/// <summary>
/// One match message: who sends it, how it is delivered, its key, what confirms it and the answer when its handler fails.
/// </summary>
public sealed record LinkRouteContract(LinkType Type, Type Message, ServerRole Sender, string Delivery, string Key, string Confirm,
    string Fault);

/// <summary>The routes of the match messages on both ends.</summary>
public static class LinkMatchRoutes
{
    public static readonly TimeSpan AnswerLife = TimeSpan.FromMinutes(5);
    public const int CreatedCapacity = 4096, RetiredCapacity = 4096, ArmedCapacity = 256;

    public static IReadOnlyList<LinkRouteContract> Contract { get; } =
    [
        new(LinkType.CreateMatch, typeof(CreateMatchMessage), ServerRole.Game, "at most once (TrySend), deadline DeadlineTick",
            "MatchId", "Created or Refused", "Refused{invalid|error}"),
        new(LinkType.Created, typeof(CreatedMessage), ServerRole.Battle, "answer", "MatchId", "-", "-"),
        new(LinkType.Refused, typeof(RefusedMessage), ServerRole.Battle, "answer", "Id", "-", "-"),
        new(LinkType.Revoke, typeof(RevokeMessage), ServerRole.Game, "outbox", "MatchId", "Ack", "Ack"),
        new(LinkType.SourceClosed, typeof(SourceClosedMessage), ServerRole.Game, "best effort (TrySend)", "-", "-", "-"),
        new(LinkType.RetireSource, typeof(RetireSourceMessage), ServerRole.Battle, "outbox",
            "GameEpoch/SourceConnectionId/Generation", "Retired", "Retired{false, error}"),
        new(LinkType.Retired, typeof(RetiredMessage), ServerRole.Game, "answer", "GameEpoch/SourceConnectionId/Generation", "-", "-"),
        new(LinkType.MatchFinished, typeof(MatchFinishedMessage), ServerRole.Battle, "outbox and spill (a result); outbox (arms only)",
            "MatchId", "Armed and Durable (arms only: Armed)",
            "Armed{error} for an arming that throws; nothing for a storage hand-over that throws (sent again)"),
        new(LinkType.Armed, typeof(ArmedMessage), ServerRole.Game, "answer", "MatchId", "-", "-"),
        new(LinkType.Durable, typeof(DurableMessage), ServerRole.Game, "answer", "MatchId", "-", "-"),
        new(LinkType.ReturnedToGame, typeof(ReturnedToGameMessage), ServerRole.Game, "outbox", "MatchId/CharacterId", "Ack", "Ack"),
        new(LinkType.MatchClosed, typeof(MatchClosedMessage), ServerRole.Battle, "outbox", "MatchId", "Ack", "Ack"),
    ];

    /// <summary>The town's routes; the returned caches are the kept answers.</summary>
    internal static GameMatchRoutes Install(LinkClient client, IGameMatchLink town)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(town);
        var routes = new GameMatchRoutes();
        var match = LinkMatchJsonContext.Default;
        client.Route(LinkType.Created, inbound => town.Created(inbound.Read(match.CreatedMessage)));
        client.Route(LinkType.Refused, inbound => town.Refused(inbound.Read(LinkJsonContext.Default.RefusedMessage)));
        client.Route(LinkType.RetireSource, inbound =>
        {
            var message = inbound.Read(LinkJsonContext.Default.RetireSourceMessage);
            var key = LinkMatchKeys.Retire(message.GameEpoch, message.SourceConnectionId, message.Generation);
            if (!routes.Retired.TryGet(key, out var answer))
            {
                answer = town.RetireSource(message) ?? throw new InvalidOperationException("RetireSource gave no answer.");
                if (answer.GameEpoch != message.GameEpoch || answer.SourceConnectionId != message.SourceConnectionId ||
                    answer.Generation != message.Generation || LinkMatchLimits.CheckWord(answer.Reason, "Reason") is not null)
                    throw new InvalidOperationException("RetireSource answered another connection.");
                routes.Retired.Set(key, answer);
            }
            inbound.Reply(LinkType.Retired, answer, LinkJsonContext.Default.RetiredMessage);
        }, static (inbound, _) =>
        {
            var message = inbound.Read(LinkJsonContext.Default.RetireSourceMessage);
            inbound.Reply(LinkType.Retired, new RetiredMessage(message.GameEpoch, message.SourceConnectionId, message.Generation, false,
                LinkWords.Error), LinkJsonContext.Default.RetiredMessage);
        });
        client.Route(LinkType.MatchFinished, inbound =>
        {
            var message = inbound.Read(match.MatchFinishedMessage);
            var key = LinkMatchKeys.Match(message.MatchId);
            if (!routes.Armed.TryGet(key, out var armed))
            {
                armed = Arm(client, town, message);
                routes.Armed.Set(key, armed);
            }
            inbound.Reply(LinkType.Armed, armed, match.ArmedMessage);
            if (message.Result is not null)
            {
                var id = message.MatchId;
                town.Submit(message, outcome =>
                    client.TrySend(LinkType.Durable, new DurableMessage(id, outcome), LinkMatchJsonContext.Default.DurableMessage));
            }
        });
        client.Route(LinkType.MatchClosed, inbound =>
        {
            var message = inbound.Read(match.MatchClosedMessage);
            try
            {
                town.MatchClosed(message);
            }
            finally
            {
                inbound.Ack(LinkMatchKeys.Match(message.MatchId));
            }
        });
        return routes;
    }

    /// <summary>
    /// The arming answer of one MatchFinished: replay and late arm nothing and never reach the town's arming; arms out of bounds arm
    /// nothing.
    /// </summary>
    private static ArmedMessage Arm(LinkClient client, IGameMatchLink town, MatchFinishedMessage message)
    {
        var count = message.Arms?.Length ?? 0;
        if (message.Replay)
            return new ArmedMessage(message.MatchId, LinkWords.Replay, new bool[count]);
        if (Environment.TickCount64 >= message.ArmByTick)
        {
            client.Lines.Warn("late-result", $"Battle link (town): match {message.MatchId} ended past its arming deadline; " +
                "late result: records only.");
            return new ArmedMessage(message.MatchId, LinkWords.ArmLate, new bool[count]);
        }
        if (LinkMatchLimits.CheckArms(message) is { } problem)
        {
            client.Counters.CountFault();
            client.Lines.Warn("arms-invalid", $"Battle link (town): match {message.MatchId} arms nothing: {problem}.");
            return new ArmedMessage(message.MatchId, LinkWords.ArmError, new bool[count]);
        }
        if (count == 0)
            return new ArmedMessage(message.MatchId, LinkWords.Armed, []);
        try
        {
            var seats = town.Arm(message);
            if (seats is null || seats.Length != count)
                throw new InvalidOperationException("The arming gave a flag per arm.");
            return new ArmedMessage(message.MatchId, LinkWords.Armed, seats);
        }
        catch (Exception exception)
        {
            client.Counters.CountFault();
            if (client.Lines.For(LinkType.MatchFinished).Admit($"Battle link (town): the arming of match {message.MatchId} failed " +
                    $"({LinkLines.Describe(exception)}); nothing counts as armed.") is { } line)
                ConsoleLog.Warning(line);
            return new ArmedMessage(message.MatchId, LinkWords.ArmError, new bool[count]);
        }
    }

    /// <summary>The Battle process's routes; the returned cache holds the answers to CreateMatch.</summary>
    internal static BattleMatchRoutes Install(LinkServer server, IBattleMatchLink battle)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(battle);
        var routes = new BattleMatchRoutes();
        var match = LinkMatchJsonContext.Default;
        server.Route(LinkType.CreateMatch, inbound =>
        {
            var message = inbound.Read(match.CreateMatchMessage);
            if (!routes.Created.TryGet(message.MatchId, out var answer))
            {
                answer = Create(server, battle, inbound, message);
                routes.Created.Set(message.MatchId, answer);
            }
            Answer(inbound, answer);
        }, (inbound, exception) =>
        {
            var id = Guid.Empty;
            try
            {
                id = inbound.Read(match.CreateMatchMessage).MatchId;
            }
            catch (Exception unreadable) when (unreadable is JsonException or NotSupportedException or ArgumentException)
            {
            }
            var answer = LinkCreateAnswer.Refuse(id, exception is ArgumentException or InvalidDataException or JsonException or FormatException
                ? LinkWords.Invalid
                : LinkWords.Error);
            if (id != Guid.Empty)
                routes.Created.Set(id, answer);
            Answer(inbound, answer);
        });
        server.Route(LinkType.Revoke, inbound =>
        {
            var message = inbound.Read(match.RevokeMessage);
            try
            {
                battle.Revoke(message);
            }
            finally
            {
                inbound.Ack(LinkMatchKeys.Match(message.MatchId));
            }
        });
        server.Route(LinkType.SourceClosed, inbound => battle.SourceClosed(inbound.Read(match.SourceClosedMessage)));
        server.Route(LinkType.Retired, inbound => battle.Retired(inbound.Read(LinkJsonContext.Default.RetiredMessage)));
        server.Route(LinkType.Armed, inbound =>
        {
            var message = inbound.Read(match.ArmedMessage);
            try
            {
                battle.Armed(message);
            }
            finally
            {
                inbound.Confirm(LinkType.MatchFinished, LinkMatchKeys.Match(message.MatchId), LinkConfirm.Armed);
            }
        });
        server.Route(LinkType.Durable, inbound =>
        {
            var message = inbound.Read(match.DurableMessage);
            try
            {
                battle.Durable(message);
            }
            finally
            {
                var key = LinkMatchKeys.Match(message.MatchId);
                if (message.Outcome == LinkWords.Refused)
                    server.Settle(LinkType.MatchFinished, key);
                else
                    inbound.Confirm(LinkType.MatchFinished, key, LinkConfirm.Durable);
            }
        });
        server.Route(LinkType.ReturnedToGame, inbound =>
        {
            var message = inbound.Read(match.ReturnedToGameMessage);
            try
            {
                battle.ReturnedToGame(message);
            }
            finally
            {
                inbound.Ack(LinkMatchKeys.Returned(message.MatchId, message.CharacterId));
            }
        });
        return routes;
    }

    /// <summary>The answer to a CreateMatch not answered before.</summary>
    private static LinkCreateAnswer Create(LinkServer server, IBattleMatchLink battle, LinkInbound inbound, CreateMatchMessage message)
    {
        if (LinkMatchLimits.Check(message) is { } problem)
        {
            server.Lines.Warn("create-invalid", $"Battle link: CreateMatch {message.MatchId} refused: {problem}.");
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.Invalid);
        }
        if (message.GameEpoch != inbound.PeerEpoch)
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.Invalid);
        if (Environment.TickCount64 > message.DeadlineTick)
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.Late);
        if (server.Session is not { Mode: LinkMode.Place })
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.ModeNotPlace);
        if (server.Health() is not { Accepting: true, Wedged: false })
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.NotAccepting);
        var answer = battle.CreateMatch(message, inbound.PeerStorageIdentity)
            ?? throw new InvalidOperationException("CreateMatch gave no answer.");
        if (answer is { Created: { } created, Refused: null })
        {
            if (created.MatchId != message.MatchId || created.BattleEpoch != server.Self.Epoch)
                throw new InvalidOperationException("Created names another match or another Battle process.");
            // testing.battlePortAdmission leasedAddresses: the seats' addresses reach the public port until their leases end.
            if (Transport.BattlePortAdmission.Filters) foreach (var lease in message.Leases) Transport.BattlePortAdmission.Allow(lease.Address, lease.ExpiresAtTick);
            return answer;
        }
        if (answer is { Created: null, Refused: { } refused } && refused.Id == message.MatchId &&
            LinkMatchLimits.CheckWord(refused.Reason, "Reason") is null)
            return answer;
        throw new InvalidOperationException("CreateMatch answered neither Created nor Refused for this match.");
    }

    private static void Answer(LinkInbound inbound, LinkCreateAnswer answer)
    {
        if (answer.Created is { } created)
            inbound.Reply(LinkType.Created, created, LinkMatchJsonContext.Default.CreatedMessage);
        else
            inbound.Reply(LinkType.Refused, answer.Refused!, LinkJsonContext.Default.RefusedMessage);
    }
}

/// <summary>The answers the town keeps: Retired by (epoch, connection, generation), Armed by match.</summary>
internal sealed class GameMatchRoutes
{
    public LinkTtlCache<string, RetiredMessage> Retired { get; } = new(LinkMatchRoutes.AnswerLife, LinkMatchRoutes.RetiredCapacity);
    public LinkTtlCache<string, ArmedMessage> Armed { get; } = new(LinkMatchRoutes.AnswerLife, LinkMatchRoutes.ArmedCapacity);
}

/// <summary>The answers the Battle process keeps: Created or Refused by match.</summary>
internal sealed class BattleMatchRoutes
{
    public LinkTtlCache<Guid, LinkCreateAnswer> Created { get; } = new(LinkMatchRoutes.AnswerLife, LinkMatchRoutes.CreatedCapacity);
}

/// <summary>The sends of the match messages, each with its delivery and key from <see cref="LinkMatchRoutes.Contract"/>.</summary>
public static class LinkMatchSend
{
    internal static bool CreateMatch(LinkClient client, CreateMatchMessage message, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(client);
        problem = LinkMatchLimits.Check(message);
        if (problem is null && !LinkMatchLimits.Fits(message, LinkMatchJsonContext.Default.CreateMatchMessage))
            problem = $"the request is above {LinkMatchLimits.MessageBytes} B";
        return problem is null && client.TrySend(LinkType.CreateMatch, message, LinkMatchJsonContext.Default.CreateMatchMessage);
    }

    internal static LinkEnqueue Revoke(LinkClient client, RevokeMessage message, TimeSpan lifetime) =>
        client.TryEnqueue(LinkType.Revoke, LinkMatchKeys.Match(message.MatchId), message, LinkMatchJsonContext.Default.RevokeMessage,
            LinkConfirm.Ack, lifetime);

    internal static bool SourceClosed(LinkClient client, SourceClosedMessage message) =>
        client.TrySend(LinkType.SourceClosed, message, LinkMatchJsonContext.Default.SourceClosedMessage);

    internal static LinkEnqueue ReturnedToGame(LinkClient client, ReturnedToGameMessage message, TimeSpan lifetime) =>
        client.TryEnqueue(LinkType.ReturnedToGame, LinkMatchKeys.Returned(message.MatchId, message.CharacterId), message,
            LinkMatchJsonContext.Default.ReturnedToGameMessage, LinkConfirm.Ack, lifetime);

    internal static LinkEnqueue RetireSource(LinkServer server, RetireSourceMessage message, TimeSpan lifetime) =>
        server.TryEnqueue(LinkType.RetireSource, LinkMatchKeys.Retire(message.GameEpoch, message.SourceConnectionId, message.Generation),
            message, LinkJsonContext.Default.RetireSourceMessage, LinkConfirm.Retired, lifetime);

    internal static LinkEnqueue MatchFinished(LinkServer server, MatchFinishedMessage message, Guid? storageIdentity,
        TimeSpan armsOnlyLifetime)
    {
        ArgumentNullException.ThrowIfNull(message);
        var key = LinkMatchKeys.Match(message.MatchId);
        var info = LinkMatchJsonContext.Default.MatchFinishedMessage;
        return message.Result is null
            ? server.TryEnqueue(LinkType.MatchFinished, key, message, info, LinkConfirm.Armed, armsOnlyLifetime)
            : server.TryEnqueueResult(LinkType.MatchFinished, key, message, message with { Arms = [], Replay = true }, info,
                LinkConfirm.Armed | LinkConfirm.Durable, storageIdentity);
    }

    internal static LinkEnqueue MatchClosed(LinkServer server, MatchClosedMessage message, TimeSpan lifetime) =>
        server.TryEnqueue(LinkType.MatchClosed, LinkMatchKeys.Match(message.MatchId), message,
            LinkMatchJsonContext.Default.MatchClosedMessage, LinkConfirm.Ack, lifetime);
}
