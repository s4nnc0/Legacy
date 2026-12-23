using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>The quest engine of the town under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
public static partial class QuestBoard
{
    // Completed: a Courtyard quest's hand-in without a panel (1680203, a success below S; CourtyardQuests.cs).
    private enum ScriptKind { Offer, Continue, HandIn, Fail, Completed }

    private sealed record OpenList(WorldSnapshot World, int Account, int Character, int Scene, int Target, int Giver,
        IReadOnlyList<QuestRow> Rows);

    private sealed record Pending(int Selector, ushort Quest, int Attempt, ScriptKind Kind, ushort Client, int Scene, string? RewardKey);

    private sealed class State
    {
        public readonly object Gate = new();
        public OpenList? List;
        public Pending? Script;
        /// <summary>
        /// The scripts this engine started on the session (bounded): a late C2S 1114 of one is answered {seq, 1} (QuestBoard.Late.cs).
        /// </summary>
        public readonly HashSet<int> Started = [];
        /// <summary>testing.progression retail: <see cref="Started"/> in the order of their first start (QuestBoard.Late.cs).</summary>
        public readonly Queue<int> StartedOrder = new();
    }

    private static readonly ConditionalWeakTable<GameSessionContext, State> States = new();

    /// <summary>The quests never shown in Quest History (the tutorial chain: their records are the steps' own).</summary>
    public static readonly IReadOnlySet<ushort> HiddenFromHistory = new HashSet<ushort> { 573, 574, 545, 546 };

    /// <summary>The clock of the repeat timers and the records.</summary>
    public static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// The 1114 dispatcher row of this engine: its scripts (offer, Continue / Abandon, 0203) are its own while outstanding.
    /// </summary>
    public const string ScriptRows = "quest engine";

    /// <summary>
    /// The menu as drawn under retail: the Quest row of the Market NPCs, the Marshal and the Clerk is the list 191
    /// (<see cref="QuestRules.RowKind"/>).
    /// </summary>
    public static IReadOnlyList<CityNpcMenus.MenuRow> Layout(ushort menuKey, IReadOnlyList<CityNpcMenus.MenuRow> layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (QuestRules.RowKind(menuKey) != CityNpcMenus.QuestList || !layout.Any(row => row.Command == CityNpcMenus.Quest && row.Children.Count == 0))
            return layout;
        return [.. layout.Select(row => row.Command == CityNpcMenus.Quest && row.Children.Count == 0 ? new CityNpcMenus.MenuRow(CityNpcMenus.QuestList) : row)];
    }

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        // The client's sequences count from 1; a request of sequence 0 is no client's and keeps its old handler.
        if (packet.Length >= 6 && BinaryPrimitives.ReadInt32BigEndian(packet[2..]) == 0 && opcode is not ((ushort)GameOpcode.NpcInteraction or (ushort)GameOpcode.GameSync))
            return false;
        switch (opcode)
        {
            case (ushort)GameOpcode.NpcInteraction:
                if (States.TryGetValue(session, out var clicked))
                    lock (clicked.Gate)
                        clicked.List = null;
                return false;
            case (ushort)GameOpcode.GameSync:
                Abandoned(session, "GameSync");
                return false;
            case (ushort)GameOpcode.SceneTaskData when packet.Length == 13:
                return BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) switch
                {
                    QuestWireCodec.OfferTask => Answer(Offer(session, packet, world, repository), out result),
                    QuestWireCodec.ListTask => Answer(List(session, packet, world, repository), out result),
                    QuestWireCodec.ConfirmTask when !session.ClickMenuOpen => Answer(Confirm(session, packet, repository), out result),
                    _ => false,
                };
            case (ushort)GameOpcode.SceneTaskAction when packet.Length == 17 &&
                                                         BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == QuestWireCodec.ListTask:
                return Answer(Pick(session, packet, world, repository), out result);
            case QuestWireCodec.ExecuteOpcode when packet.Length == 10:
                return Execute(session, packet, world, repository, out result);
            case QuestWireCodec.HistoryOpcode when packet.Length == 10:
                return Answer(History(session, packet, repository), out result);
            case (ushort)GameOpcode.ClientScriptCompletion when packet.Length == 14:
                // A 1114 no row takes of a script this engine started under a list 191: {seq, 1}, never {seq, 0} (QuestBoard.Late.cs).
                return ScriptCompletions.TryDispatch(session, packet, repository, world, out result) || Late(session, packet, out result);
            case 0x035D or 0x0360:
                return Panel(session, packet, repository, opcode, out result);
            default:
                return false;
        }
    }

    private static GameProtocolResult Offer(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var silent = GameProtocolResult.One(QuestWireCodec.BuildSilent(sequence, QuestWireCodec.OfferTask));
        if (!TryRow(session, world, target, CityNpcMenus.Quest, out var npc, out var giver) || Progress(session, repository) is not { } progress)
        {
            Log(session, $"0A0B 180 (seq {sequence}, target 0x{target:X8}): no Quest row of an open menu or no record; silent {{seq, −1, 180}}.");
            return silent;
        }
        var now = Clock();
        var held = Held(progress);
        var client = ClientOf(npc, giver);
        // (a) a report, (b) an accepted quest of this giver, in the order they were taken.
        foreach (var active in Own(progress, giver))
        {
            if (Script(active) is not { } script)
                continue;
            if (!CanStart(session))
                break;
            var reply = QuestWireCodec.BuildOffer(sequence, active.QuestId, held, QuestRules.HistoryByte(progress, active.QuestId), active.Client, full: false);
            return Start(session, repository, npc, active, script, reply, $"0A0B 180 (seq {sequence}): {Describe(active)} of {npc.Label}");
        }
        var offer = Offers(progress, giver, now).FirstOrDefault();
        if (offer is not null && held >= QuestRules.MaximumActive)
        {
            Log(session, $"0A0B 180 (seq {sequence}): quest {offer.Id} of {npc.Label} with {held} held: F = −1, no script (text 32:605).");
            return GameProtocolResult.One(QuestWireCodec.BuildOffer(sequence, offer.Id, held, QuestRules.HistoryByte(progress, offer.Id), client, full: true));
        }
        if (offer is not null && CanStart(session))
        {
            var reply = QuestWireCodec.BuildOffer(sequence, offer.Id, held, QuestRules.HistoryByte(progress, offer.Id), client, full: false);
            return StartOffer(session, npc, offer, client, reply, $"0A0B 180 (seq {sequence}): offer of quest {offer.Id} by {npc.Label}");
        }
        Log(session, $"0A0B 180 (seq {sequence}): {npc.Label} has no quest for this character ({held} held); silent {{seq, −1, 180}}.");
        return silent;
    }

    private static GameProtocolResult List(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var silent = GameProtocolResult.One(QuestWireCodec.BuildSilent(sequence, QuestWireCodec.ListTask));
        if (!TryRow(session, world, target, CityNpcMenus.QuestList, out var npc, out var giver) || Progress(session, repository) is not { } progress)
        {
            Log(session, $"0A0B 191 (seq {sequence}, target 0x{target:X8}): no Quest row of an open menu or no record; silent {{seq, −1, 191}}.");
            return silent;
        }
        var rows = Rows(progress, giver, ClientOf(npc, giver), Clock());
        var state = States.GetValue(session, _ => new State());
        lock (state.Gate)
            state.List = rows.Count == 0 ? null : new OpenList(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, giver, rows);
        if (rows.Count == 0)
        {
            Log(session, $"0A0B 191 (seq {sequence}): {npc.Label} lists nothing for this character; silent {{seq, −1, 191}}.");
            return silent;
        }
        Log(session, $"0A0B 191 (seq {sequence}): {npc.Label} lists {string.Join(", ", rows.Select(row => $"{row.Quest}:{row.Status}"))} ({Held(progress)} held).");
        return GameProtocolResult.One(QuestWireCodec.BuildList(sequence, QuestWireCodec.ListTask, Held(progress), rows));
    }

    /// <summary>
    /// The rows of the list 191 of a giver: its active quests (1 accepted / executing, 2 done / failed) and its offers (3), grade first,
    /// then by name.
    /// </summary>
    internal static IReadOnlyList<QuestRow> Rows(CharacterProgress progress, int giver, ushort client, DateTimeOffset now)
    {
        var rows = new List<(QuestDefinition Quest, QuestRow Row)>();
        foreach (var active in Own(progress, giver))
        {
            QuestCatalog.TryGet(active.QuestId, out var quest);
            rows.Add((quest, new QuestRow(active.QuestId, StatusOf(active), QuestRules.HistoryByte(progress, active.QuestId), active.Client)));
        }
        foreach (var quest in Offers(progress, giver, now))
            rows.Add((quest, new QuestRow(quest.Id, QuestRow.Available, QuestRules.HistoryByte(progress, quest.Id), client)));
        return [.. rows.OrderBy(item => item.Quest.Grade).ThenBy(item => item.Quest.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Quest.Id).Take(QuestWireCodec.MaximumListRows).Select(item => item.Row)];
    }

    private static GameProtocolResult Pick(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var picked = BinaryPrimitives.ReadUInt16BigEndian(packet[15..]);
        var refused = GameProtocolResult.One(QuestWireCodec.BuildListAction(sequence, QuestWireCodec.ConditionsChanged));
        var state = States.GetValue(session, _ => new State());
        OpenList? list;
        lock (state.Gate)
            list = state.List;
        if (length != 2 || list is null || !ReferenceEquals(list.World, world) || list.Account != session.AccountId ||
            list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey || list.Target != target ||
            session.PendingSceneKey != 0 || list.Rows.All(row => row.Quest != picked) ||
            !CityNpcRoster.TryFind(session, list.Scene, target, out var npc) || Progress(session, repository) is not { } progress)
        {
            Log(session, $"0A03 191 (seq {sequence}): quest {picked} is not a row of the list this character holds; text 16:278.");
            return refused;
        }
        var row = list.Rows.First(item => item.Quest == picked);
        var now = Clock();
        var held = Held(progress);
        var accept = QuestWireCodec.BuildListAction(sequence, 1);
        var active = Own(progress, list.Giver).FirstOrDefault(item => item.QuestId == picked);
        if (row.Status == QuestRow.Available && active is null && held < QuestRules.MaximumActive && CanStart(session) &&
            QuestCatalog.TryGet(picked, out var quest) && QuestRules.Offerable(progress, quest, now) && QuestRules.GivenBy(quest, list.Giver))
            return StartOffer(session, npc, quest, ClientOf(npc, list.Giver), accept, $"0A03 191 (seq {sequence}): offer of quest {picked}");
        if (row.Status != QuestRow.Available && active is not null && StatusOf(active) == row.Status && CanStart(session) &&
            Script(active) is { } script)
            return Start(session, repository, npc, active, script, accept, $"0A03 191 (seq {sequence}): {Describe(active)}");
        Log(session, $"0A03 191 (seq {sequence}): quest {picked} (row status {row.Status}) no longer holds ({held} held); text 16:278.");
        return refused;
    }

    private static GameProtocolResult Confirm(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var progress = Progress(session, repository);
        var rows = progress is null ? [] : ConfirmRows(progress);
        if (rows.Count == 0)
        {
            Log(session, $"0A0B 44 (seq {sequence}): no quest held; silent {{seq, −1, 44}}.");
            return GameProtocolResult.One(QuestWireCodec.BuildSilent(sequence, QuestWireCodec.ConfirmTask));
        }
        Log(session, $"0A0B 44 (seq {sequence}): {string.Join(", ", rows.Select(row => $"{row.Quest}:{row.Status}"))}.");
        return GameProtocolResult.One(QuestWireCodec.BuildList(sequence, QuestWireCodec.ConfirmTask, Held(progress!), rows));
    }

    internal static IReadOnlyList<QuestRow> ConfirmRows(CharacterProgress progress) =>
        [.. ByGradeThenName(progress.ActiveQuests.Where(active => QuestCatalog.IsSendable(active.QuestId)))
            .Take(QuestWireCodec.MaximumShortRows)
            .Select(active => new QuestRow(active.QuestId, StatusOf(active), QuestRules.HistoryByte(progress, active.QuestId), active.Client))];

    /// <summary>The order of the rows of 191, 44 and 110F: grade, then name (case ignored), then id.</summary>
    private static IEnumerable<ActiveQuest> ByGradeThenName(IEnumerable<ActiveQuest> held) =>
        held.Select(active => (Active: active, Quest: QuestCatalog.TryGet(active.QuestId, out var quest) ? quest : null))
            .OrderBy(item => item.Quest?.Grade ?? int.MaxValue).ThenBy(item => item.Quest?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Active.QuestId).Select(item => item.Active);

    private static bool Execute(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (session.PendingSceneKey != 0 || !CityNpcMenus.TryGetOpen(session, out var menu) || !ReferenceEquals(menu.World, world) ||
            menu.Account != session.AccountId || menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            !menu.Rows.Contains(CityNpcMenus.ExecuteQuest) || BinaryPrimitives.ReadInt32BigEndian(packet[6..]) != menu.EntityId ||
            !CityNpcRoster.TryFind(session, menu.Scene, menu.EntityId, out var clerk) || clerk.RoleCode != CityNpcRoster.ClerkRole ||
            Progress(session, repository) is not { } progress)
            return false;
        var rows = ExecuteRows(progress);
        if (rows.Count == 0)
            return false; // The Clerk's empty list (CityClerk).
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(QuestWireCodec.BuildExecute(sequence, Held(progress), rows));
        // The Clerk and the quests of this list for its 0803 / 0805 (CityQuestRoom.cs).
        CityQuestRoom.Listed(session, clerk.EntityId, rows.Select(row => row.Quest));
        Log(session, $"110F (seq {sequence}): Execute Quest lists {string.Join(", ", rows.Select(row => row.Quest))}.");
        return true;
    }

    internal static IReadOnlyList<QuestRow> ExecuteRows(CharacterProgress progress) =>
        [.. ByGradeThenName(progress.ActiveQuests.Where(active => active.State == QuestState.Accepted && QuestCatalog.TryGet(active.QuestId, out var quest) &&
                QuestRules.InScope(quest) && QuestRooms.IsOpen(active.QuestId)))
            .Take(QuestWireCodec.MaximumShortRows)
            .Select(active => new QuestRow(active.QuestId, QuestRow.Executed, QuestRules.HistoryByte(progress, active.QuestId), active.Client))];

    private static GameProtocolResult History(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var records = Progress(session, repository) is { } progress ? HistoryRecords(progress) : [];
        Log(session, $"1129 (seq {sequence}): Quest History, {records.Count} quest(s).");
        return GameProtocolResult.One(QuestWireCodec.BuildHistory(sequence, records));
    }

    /// <summary>The records of 1129: the quests handed in with Experience (not the tutorial chain), in the order of the record.</summary>
    internal static IReadOnlyList<(ushort Quest, byte Flags)> HistoryRecords(CharacterProgress progress) =>
        [.. progress.QuestHistory.Where(entry => entry.Completions > 0 && entry.Flags.HasFlag(QuestHistoryFlags.Experience) &&
                QuestCatalog.IsSendable(entry.QuestId) && !HiddenFromHistory.Contains(entry.QuestId))
            .Take(QuestWireCodec.MaximumHistory).Select(entry => (entry.QuestId, (byte)((byte)entry.Flags & 7)))];

    /// <summary>
    /// The 1114 row of this engine (<see cref="ScriptCompletions"/>): the outstanding offer, Continue / Abandon or 0203 script it started;
    /// the choice by the script's own values.
    /// </summary>
    internal static bool Completion(GameSessionContext session, IGameRepository repository, uint sequence, int value, int selector)
    {
        if (!States.TryGetValue(session, out var state))
            return false;
        Pending? pending;
        lock (state.Gate)
        {
            pending = state.Script;
            if (pending is null || pending.Selector != selector || pending.Kind == ScriptKind.HandIn)
                return false;
            state.Script = null;
        }
        var done = Choose(session, repository, pending, value);
        Log(session, $"1114 (seq {sequence}) of {selector} value {value}: {done}; answered {{seq, 1}}.");
        return true;
    }

    private static string Choose(GameSessionContext session, IGameRepository repository, Pending pending, int value)
    {
        if (QuestProgressStore.Of(repository) is not { } quests || CharacterOf(session, repository) is not { } identity)
            return "no records, nothing changed";
        if (!QuestCatalog.TryGet(pending.Quest, out var quest))
            return "no such quest";
        try
        {
            switch (pending.Kind)
            {
                case ScriptKind.Offer when QuestCatalog.TryGetOffer(pending.Selector, out _, out var offer):
                    if (value == offer.No)
                        return "No: nothing changed";
                    if (value != offer.Yes)
                        return Warn(session, $"value {value} is neither Yes {offer.Yes} nor No {offer.No} of {pending.Selector}: nothing changed");
                    var now = Clock();
                    var accepted = quests.TryAcceptOffer(identity, quest.Id, now, pending.Client, progress => QuestRules.Offerable(progress, quest, now));
                    return accepted.Outcome == QuestChangeOutcome.Applied ? $"Yes: quest {quest.Id} accepted"
                        : Warn(session, $"Yes: quest {quest.Id} not accepted ({accepted.Outcome})");
                case ScriptKind.Continue when QuestCatalog.TryGetContinue(pending.Selector, out _, out var choice):
                    if (value == choice.Continue)
                        return "Continue: nothing changed";
                    if (value != choice.Abandon)
                        return Warn(session, $"value {value} is neither Continue {choice.Continue} nor Abandon {choice.Abandon}: nothing changed");
                    var abandoned = quests.TryAbandon(identity, quest.Id, Clock());
                    return abandoned.Outcome == QuestChangeOutcome.Applied ? $"Abandon: quest {quest.Id} abandoned, its timer started"
                        : Warn(session, $"Abandon: quest {quest.Id} not abandoned ({abandoned.Outcome})");
                // testing.progression retail: a Courtyard quest's success below S handed in by 1680203 (its 12 1 0): Completed, its history
                // and completions, no item, no wait (CourtyardQuests.cs).
                case ScriptKind.Completed:
                    var completed = quests.TryHandIn(identity, quest.Id, pending.Attempt, Clock());
                    return completed.Outcome == QuestChangeOutcome.Applied ? $"{pending.Selector}: quest {quest.Id} completed (history, no item, no wait)"
                        : Warn(session, $"{pending.Selector}: quest {quest.Id} not handed in ({completed.Outcome})");
                case ScriptKind.Fail:
                    var failed = quests.TryHandIn(identity, quest.Id, pending.Attempt, Clock());
                    return failed.Outcome == QuestChangeOutcome.Applied ? $"0203: failed quest {quest.Id} reported (no history, no timer)"
                        : Warn(session, $"0203: quest {quest.Id} not reported ({failed.Outcome})");
                default:
                    return "a script of command 45 is handed in on 0360: nothing changed";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Warn(session, $"the storage failed ({exception.GetType().Name}): nothing changed");
        }
    }

    // ---- the hand-in's reward panel

    private static bool Panel(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, ushort opcode,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!States.TryGetValue(session, out var state))
            return false;
        Pending? pending;
        lock (state.Gate)
            pending = state.Script;
        if (pending is not { Kind: ScriptKind.HandIn } || session.OutstandingClientScript != pending.Selector ||
            !SettlementProtocol.TryProcess(session, packet, repository, out result))
            return false;
        if (opcode == 0x035D)
        {
            // {seq, −1}: the panel retired before its windows, no 0360 follows; the quest stays to be handed in again.
            if (result.Frames.Count > 0 && result.Frames[0].Packets.Count > 0 && result.Frames[0].Packets[0].Length == 10)
                Finish(session, state, pending, "035D refused: the hand-in waits for the next visit");
            return true;
        }
        var shown = SettlementProtocol.ShownWithoutItems(session, pending.RewardKey!);
        // testing.progression retail: a Courtyard quest's panel with its items (Herbal Tea of S) is handed in on its 0360 as well.
        if (Configuration.ProgressionRules.Retail && !shown && CourtyardQuests.TryGet(pending.Quest, out _)) shown = SettlementProtocol.ShownFor(session, pending.RewardKey!);
        var outcome = "not recorded (no panel of its offer)";
        if (shown && QuestProgressStore.Of(repository) is { } quests && CharacterOf(session, repository) is { } identity)
        {
            try
            {
                outcome = quests.TryHandIn(identity, pending.Quest, pending.Attempt, Clock()).Outcome.ToString();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                outcome = $"not recorded (the storage failed, {exception.GetType().Name})";
            }
        }
        Finish(session, state, pending, $"0360: hand-in of quest {pending.Quest} attempt {pending.Attempt} {outcome}");
        return true;
    }

    private static void Finish(GameSessionContext session, State state, Pending pending, string what)
    {
        lock (state.Gate)
            if (ReferenceEquals(state.Script, pending))
                state.Script = null;
        if (session.OutstandingClientScript == pending.Selector)
            session.OutstandingClientScript = null;
        Log(session, what + ".");
    }

    public static void Aborted(GameSessionContext session, int script)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (States.TryGetValue(session, out var state))
            lock (state.Gate)
                if (state.Script is { } pending && session.OutstandingClientScript == pending.Selector)
                    session.OutstandingClientScript = null;
        Abandoned(session, $"7605 (the VM's script {script})");
    }

    private static void Abandoned(GameSessionContext session, string by)
    {
        if (!States.TryGetValue(session, out var state))
            return;
        Pending? pending;
        lock (state.Gate)
        {
            pending = state.Script;
            state.Script = null;
            if (by == "GameSync")
                state.List = null;
        }
        if (pending is null)
            return;
        if (pending.RewardKey is { } key)
            SettlementProtocol.Withdraw(session, key);
        Log(session, $"{by}: the script {pending.Selector} of quest {pending.Quest} gets no 1114; nothing recorded.");
    }

    private static GameProtocolResult StartOffer(GameSessionContext session, CityNpc npc, QuestDefinition quest, ushort client,
        byte[] reply, string what)
    {
        var offer = quest.Offer!;
        Own(session, new Pending(offer.Selector, quest.Id, 0, ScriptKind.Offer, client, session.CurrentSceneKey, null));
        Log(session, $"{what}: then 7602 {offer.Selector} (Yes {offer.Yes} / No {offer.No}).");
        return GameProtocolResult.Aggregate(reply, ScriptStart(offer.Selector, npc));
    }

    private static GameProtocolResult Start(GameSessionContext session, IGameRepository repository, CityNpc npc, ActiveQuest active,
        int script, byte[] reply, string what)
    {
        // A report script with command 45 (every 0204 / 0205 / 0206, and 0203 of 10, 15, 124, 158) opens the reward panel and sends no
        // 1114: it is handed in on 0360.
        var panel = QuestCatalog.TryGet(active.QuestId, out var quest) && quest.HandIns.Contains(script);
        var kind = active.State switch
        {
            QuestState.Accepted => ScriptKind.Continue,
            _ when panel => ScriptKind.HandIn,
            // testing.progression retail: a Courtyard quest's success below S, 1680203 (CourtyardQuests.cs).
            _ when Configuration.ProgressionRules.Retail && CourtyardQuests.IsCompletedScript(active, script) => ScriptKind.Completed,
            _ => ScriptKind.Fail,
        };
        string? key = null;
        if (kind == ScriptKind.HandIn)
        {
            key = HandInKey(active.QuestId, active.Attempt);
            // The Quest Evaluation of the Grade window: the done quest's letter, 1 "Failed" for a failure.
            var evaluation = active.State == QuestState.Done ? active.Evaluation : (byte)1;
            // A city quest's hand-in: the gold of its grade, Honor 0 and the domestic gains of its grade (CityQuestBattles.cs).
            if (active.State == QuestState.Done && CourtyardQuests.TryGet(active.QuestId, out var courtyard))
                SettlementProtocol.Offer(session, CourtyardQuests.SettlementOf(courtyard, active, key));
            else
            if (active.State == QuestState.Done && CityQuestBattles.TryGet(active.QuestId, out var city) && evaluation is >= 2 and <= 7)
                SettlementProtocol.Offer(session, new Settlement { RewardKey = key, QuestId = active.QuestId, Evaluation = evaluation, Honor = 0,
                    Gold = city.GoldOf(evaluation), DomesticGains = city.DomesticOf(evaluation) });
            else
            SettlementProtocol.Offer(session, new Settlement { RewardKey = key, QuestId = active.QuestId, Evaluation = evaluation });
        }
        Own(session, new Pending(script, active.QuestId, active.Attempt, kind, active.Client, session.CurrentSceneKey, key));
        Log(session, $"{what}: then 7602 {script}.");
        return GameProtocolResult.Aggregate(reply, ScriptStart(script, npc));
    }

    /// <summary>The reward key of a hand-in: the quest and its attempt (the reward once per attempt).</summary>
    public static string HandInKey(ushort quest, int attempt) => $"quest/{quest}/{attempt}";

    private static void Own(GameSessionContext session, Pending pending)
    {
        var state = States.GetValue(session, _ => new State());
        lock (state.Gate)
        {
            state.Script = pending;
            Remember(state, pending.Selector);
        }
        session.OutstandingClientScript = pending.Selector;
        session.StartedClientScripts.Add(pending.Selector);
    }

    /// <summary>7602 with the NPC in script slot 0 (the giver the script speaks for).</summary>
    private static byte[] ScriptStart(int selector, CityNpc npc) =>
        (npc.EntityId & unchecked((int)0xFF000000)) == 0x01000000
            ? CityNpcPopulation.BuildScriptStart(selector, npc.EntityId)
            : GameWireCodec.BuildClientScriptStart(selector);

    /// <summary>
    /// The script of an active quest of the engine: its report (Done: the first hand-in script; Failed: 0203), its Continue / Abandon
    /// (Accepted); none while executing.
    /// </summary>
    private static int? Script(ActiveQuest active)
    {
        // testing.progression retail: a Courtyard quest's Continue / Abandon and its hand-in by the grade (CourtyardQuests.cs).
        if (Configuration.ProgressionRules.Retail && CourtyardQuests.TryGet(active.QuestId, out _)) return CourtyardQuests.ScriptOf(active);
        if (!QuestCatalog.TryGet(active.QuestId, out var quest))
            return null;
        var script = active.State switch
        {
            QuestState.Done => quest.HandIns.FirstOrDefault(handIn => handIn != quest.Fail),
            QuestState.Failed => quest.Fail,
            QuestState.Accepted => quest.Continuation?.Selector ?? 0,
            _ => 0,
        };
        return script > 0 ? script : null;
    }

    private static byte StatusOf(ActiveQuest active) =>
        active.State is QuestState.Done or QuestState.Failed ? QuestRow.Report : QuestRow.Executed;

    /// <summary>The engine's active quests of a giver, reports first, in the order they were taken.</summary>
    private static IEnumerable<ActiveQuest> Own(CharacterProgress progress, int giver) =>
        // testing.progression retail: and the Courtyard quests of the Instructor (CourtyardQuests.InScope, never the Clerk's 110F).
        progress.ActiveQuests.Where(active => QuestCatalog.TryGet(active.QuestId, out var quest) && (QuestRules.InScope(quest) || CourtyardQuests.InScope(quest)) &&
                QuestRules.GivenBy(quest, giver))
            .OrderBy(active => active.State is QuestState.Done or QuestState.Failed ? 0 : 1);

    /// <summary>The quests a giver offers the character now, grade first and by name.</summary>
    internal static IEnumerable<QuestDefinition> Offers(CharacterProgress progress, int giver, DateTimeOffset now) =>
        QuestCatalog.All.Where(quest => QuestRules.GivenBy(quest, giver) && QuestRules.Offerable(progress, quest, now))
            .OrderBy(quest => quest.Grade).ThenBy(quest => quest.Name, StringComparer.OrdinalIgnoreCase).ThenBy(quest => quest.Id);

    /// <summary>B of 180 and h1 of the lists: the quests held (accepted, executing, done, failed).</summary>
    private static byte Held(CharacterProgress progress) => (byte)Math.Min(progress.ActiveQuests.Count, QuestRules.MaximumActive);

    /// <summary>E of a new row: the general who offers it (24:(188 + E)), 0 for every other giver.</summary>
    internal static ushort ClientOf(CityNpc npc, int giver) => giver == QuestRules.General ? npc.NameDelta : (ushort)0;

    /// <summary>A row of the open menu of this NPC in the current scene, of the given kind for the NPC's menu key.</summary>
    private static bool TryRow(GameSessionContext session, WorldSnapshot world, int target, ushort task, out CityNpc npc, out int giver)
    {
        npc = null!;
        giver = -1;
        if (session.PendingSceneKey != 0 || !CityNpcMenus.TryGetOpen(session, out var menu) || !ReferenceEquals(menu.World, world) ||
            menu.Account != session.AccountId || menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            menu.EntityId != target || !menu.Rows.Contains(task) || !CityNpcRoster.TryFind(session, menu.Scene, target, out npc) ||
            QuestRules.RowKind(npc.MenuKey) != task)
            return false;
        giver = QuestRules.GiverOf(npc.MenuKey);
        return giver >= 0;
    }

    private static bool CanStart(GameSessionContext session) =>
        session.OutstandingClientScript is null && session.PendingSceneKey == 0 && session.PendingFarewellRemoval == 0;

    private static CharacterProgress? Progress(GameSessionContext session, IGameRepository repository)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static CharacterProgressIdentity? CharacterOf(GameSessionContext session, IGameRepository repository) =>
        repository.GetCharacter(session.AccountId, session.CharacterId) is { } character ? CharacterProgressIdentity.Of(character) : null;

    private static string Describe(ActiveQuest active) => $"quest {active.QuestId} ({active.State}, attempt {active.Attempt})";

    private static bool Answer(GameProtocolResult reply, out GameProtocolResult result)
    {
        result = reply;
        return true;
    }

    private static void Log(GameSessionContext session, string text) => ConsoleLog.Info($"Game[{session.ConnectionId}] Quest: {text}");

    private static string Warn(GameSessionContext session, string text)
    {
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Quest: {text}.");
        return text;
    }
}
