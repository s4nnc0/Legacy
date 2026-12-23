using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

public static class FirstBattleReward
{
    /// <summary>The reward's key, one a character; the items' key is this with <see cref="SettlementProtocol.ItemsKeySuffix"/>.</summary>
    public const string RewardKey = "573/reward";

    /// <summary>Quest 573 in the Grade window.</summary>
    public const ushort QuestId = 573;

    /// <summary>The Honor of grade S.</summary>
    public const uint HonorS = 200;

    public const byte LieutenantMajor = 3;

    /// <summary>The Tortoise Amulet, one piece for every grade.</summary>
    public const ushort TortoiseAmulet = 26;
    public const int TortoiseAmuletCount = 1;

    /// <summary>The client's item table (LoadData 4003/0000.bin table 6) has 937 rows; rows 476..569 carry no name.</summary>
    public const int ItemTableRows = 937;
    public const ushort FirstUnnamedRow = 476, LastUnnamedRow = 569;

    private static readonly ConditionalWeakTable<GameSessionContext, State> States = new();

    public static bool IsNamed(ushort itemId) =>
        itemId < ItemTableRows && itemId is not (>= FirstUnnamedRow and <= LastUnnamedRow) && SettlementProtocol.IsListable(itemId);

    /// <summary>The settlement of quest 573 for the character's record (its grade, its Status, whether the reward was given).</summary>
    public static Settlement For(CharacterProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return Build(progress.FirstBattleEvaluation, progress.AppliedRewardKeys.Contains(RewardKey, StringComparer.Ordinal),
            progress.Status, [new SettlementItem(TortoiseAmulet, TortoiseAmuletCount)]);
    }

    /// <summary>
    /// The settlement for a grade: S (7) Honor 200 and, when the stored Status is below 3, Status 3 (a reward never lowers a rank); any
    /// other grade Honor 0; Gold 0.
    /// </summary>
    public static Settlement Build(byte evaluation, bool given, byte status, IReadOnlyList<SettlementItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Any(item => item is null || !IsNamed(item.ItemId)))
            throw new ArgumentException($"The First Battle lists only named rows of the item table (not {FirstUnnamedRow}..{LastUnnamedRow}, " +
                $"below {ItemTableRows}).", nameof(items));
        var s = evaluation == FirstBattleReport.GradeS && !given;
        var settlement = new Settlement
        {
            RewardKey = RewardKey,
            QuestId = QuestId,
            Evaluation = evaluation,
            Honor = s ? HonorS : 0,
            Gold = 0,
            Status = s && status < LieutenantMajor ? LieutenantMajor : null,
            Items = items,
        };
        settlement.Check();
        return settlement;
    }

    public static bool Offer(GameSessionContext session, CharacterProgress progress, int selector, int scene)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(progress);
        Settlement settlement;
        try
        {
            settlement = For(progress);
        }
        catch (ArgumentException exception)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] First Battle reward (retail): no settlement for {selector} " +
                $"({exception.Message.Split('\n')[0].Trim()}); no 7602.");
            return false;
        }
        var state = States.GetValue(session, _ => new State());
        lock (state.Gate)
        {
            state.Selector = selector;
            state.Scene = scene;
        }
        SettlementProtocol.Offer(session, settlement);
        ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle reward (retail): offered with 7602 of {selector} in 0x{scene:X8}: grade " +
            $"{settlement.Evaluation}, Honor {settlement.Honor}, Gold 0, Status {settlement.Status?.ToString() ?? "unchanged"}, Tortoise Amulet x{TortoiseAmuletCount}.");
        return true;
    }

    /// <summary>Withdraws an offer the panel did not take (C2S 7605, a scene change); <paramref name="why"/> for the log.</summary>
    public static void Withdraw(GameSessionContext session, string why)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!States.TryGetValue(session, out var state))
            return;
        int? selector;
        lock (state.Gate)
        {
            selector = state.Selector;
            state.Selector = null;
            state.Scene = 0;
        }
        if (selector is null)
            return;
        var withdrawn = SettlementProtocol.Withdraw(session, RewardKey);
        ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle reward (retail): the offer of {selector} " +
            $"{(withdrawn ? "withdrawn" : "taken already")} ({why}).");
    }

    /// <summary>C2S 035D: the offer stays for the panel only when its 7602 is the outstanding start in the scene it was made in.</summary>
    public static void PanelOpened(GameSessionContext session, int? outstanding)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!States.TryGetValue(session, out var state))
            return;
        bool bound;
        lock (state.Gate)
        {
            if (state.Selector is null)
                return;
            bound = outstanding == state.Selector && session.CurrentSceneKey == state.Scene && session.PendingSceneKey == 0;
            if (bound)
            {
                state.Selector = null;
                state.Scene = 0;
            }
        }
        if (!bound)
            Withdraw(session, $"C2S 035D while {outstanding?.ToString() ?? "no start"} is outstanding in 0x{session.CurrentSceneKey:X8}");
    }

    /// <summary>Whether the First Battle's reward is decided for good, for the way on to the Courtyard.</summary>
    public static bool IsSettled(GameSessionContext session, CharacterProgress? progress)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (progress is null || !progress.AppliedRewardKeys.Contains(RewardKey, StringComparer.Ordinal))
            return false;
        return progress.AppliedRewardKeys.Contains(RewardKey + SettlementProtocol.ItemsKeySuffix, StringComparer.Ordinal) ||
               SettlementProtocol.ShownWithoutItems(session, RewardKey);
    }

    private sealed class State
    {
        public readonly Lock Gate = new();
        public int? Selector;
        public int Scene;
    }
}
