using System.Buffers.Binary;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The step of quest 546's lesson (<see cref="QuestMissionRuntime.ItemsStep"/>).</summary>
internal enum QuestItemsStep : byte
{
    Crates,

    Officers,

    /// <summary>The second box or the time limit: the closing lines.</summary>
    Done,
}

internal sealed partial class QuestMissionRuntime
{
    internal const ushort ItemsOpeningLine = 0, ItemsCrateObjective = 1, ItemsOfficersBanner = 2, ItemsWeaponLine = 27, ItemsGearLine = 28,
        ItemsBunsLine = 29, ItemsCrateReminder = 36, ItemsOfficerReminder = 37, ItemsAccomplished = 38, ItemsTimeUpBanner = 39,
        ItemsTimeUpLine = 40, ItemsSealLine = 41, ItemsMeatbunLine = 42, ItemsSealAfter = 43, ItemsPouchReminder = 44, ItemsOfficersObjective = 47,
        ItemsBoxesReminder = 53;

    /// <summary>The opening's lines after the objective #1.</summary>
    internal static readonly ushort[] ItemsOpeningLines = [0, 11, 12, 45, 13, 14, 15];

    /// <summary>The lines after the pouch, the objective #47 after #20, then the banner #2 after #25.</summary>
    internal static readonly ushort[] ItemsPouchLines = [16, 17, 18, 19, 51, 20, 21, 22, 52, 23, 24, 54, 25];

    /// <summary>The pouch's line the objective #47 is timed from: #16.</summary>
    internal const ushort ItemsObjectiveAfterLine = 16;

    /// <summary>#47 this long after #16 went.</summary>
    internal static readonly TimeSpan ItemsOfficersObjectiveDelay = TimeSpan.FromSeconds(30);

    /// <summary>The lines after the second box, then the banner #38.</summary>
    internal static readonly ushort[] ItemsBothLines = [30, 31, 32, 33, 34];

    /// <summary>The Instructor's #0 after 02:08, then the opening's lines one after another at the client's HUD pace.</summary>
    internal static readonly TimeSpan ItemsFirstLineDelay = TimeSpan.FromSeconds(4), ItemsLineSpacing = TextTime;

    /// <summary>A reminder while the step's goal waits.</summary>
    internal static readonly TimeSpan ItemsReminderEvery = TimeSpan.FromSeconds(60);

    /// <summary>The first #36 / #44 this long after the start.</summary>
    internal static readonly TimeSpan ItemsFirstReminder = TimeSpan.FromSeconds(96);

    internal static readonly TimeSpan ItemsSquadReturn = TimeSpan.FromSeconds(40);

    /// <summary>The squads on the field at once: the 125 roles less the training officers' 20.</summary>
    internal const int ItemsSquadsAtOnce = 21;

    /// <summary>The crates' contents: 24 a meat bun of 100 Life, 19 the Imperial Seal, 9 the leather pouch.</summary>
    internal const byte MeatbunKind = 24, SealKind = 19, PouchKind = 9;

    /// <summary>The Life of kind 24 on the client's meter.</summary>
    internal const int MeatbunLife = 100;

    /// <summary>The Imperial Seal's ticks of a Musou not drained.</summary>
    internal const uint SealTicks = 600;

    /// <summary>The queue keeps this much room: a line that would pass it is dropped (the text bound of 32 is never reached).</summary>
    internal const int ItemsTextRoom = 28;

    /// <summary>Event 46's destroyer: the player's authored object.</summary>
    internal const ushort ItemsBreaker = 3;

    private readonly bool[] _itemsCrateBroken = new bool[QuestItemsCapf.Crates.Length];
    private readonly bool[] _itemsPotBroken = new bool[QuestItemsCapf.Pots.Length];
    private readonly Queue<QuestBattleCapf.Row> _itemsPendingSquads = new();
    private readonly List<(TimeSpan Due, QuestBattleCapf.Row Row)> _itemsReturns = [];
    private readonly Queue<(byte Kind, int X, int Z)> _itemsPendingDrops = new();
    private ChestCarriers _itemsCarriers = ChestCarriers.None;
    private int _itemsCratesBroken, _itemsSquadsOut, _itemsBoxes;
    private bool _itemsOfficersOut, _itemsBunsSaid, _itemsPouchDown, _itemsBoxReminderNext;
    private TimeSpan? _itemsReminderDue, _itemsObjectiveDue;

    /// <summary>Whether this is quest 546's battle.</summary>
    internal bool IsItems => _battle.Task == QuestBattleTable.Items.Task;

    /// <summary>The step of 546's lesson now.</summary>
    internal QuestItemsStep ItemsStep { get; private set; } = QuestItemsStep.Crates;

    /// <summary>The crates broken (0..3).</summary>
    internal int ItemsCratesBroken => _itemsCratesBroken;

    /// <summary>Whether the leather pouch was taken (the item of the spoils).</summary>
    internal bool ItemsPouchTaken { get; private set; }

    /// <summary>Whether the weapon box / the gear box was taken (a weapon / a gear piece of the spoils).</summary>
    internal bool ItemsWeaponTaken { get; private set; }
    internal bool ItemsGearTaken { get; private set; }

    /// <summary>Whether the four training officers took the field.</summary>
    internal bool ItemsOfficersOut => _itemsOfficersOut;

    /// <summary>The squads standing (their leaders up), waiting to come and returning.</summary>
    internal (int Out, int Pending, int Returning) ItemsSquads => (_itemsSquadsOut, _itemsPendingSquads.Count, _itemsReturns.Count);

    /// <summary>The pots' rolls: roll(2) gives 0 (a meat bun) or 1 (nothing).</summary>
    internal Func<int, int> PotRoll { get; set; } = Random.Shared.Next;

    internal static bool IsItemsObjective(ushort text) => text is 1 or 47;

    internal static bool IsItemsBanner(ushort text) => text is 2 or 38 or 39;

    internal static bool IsItemsInstructorLine(ushort text) => text is 0 or >= 11 and <= 34 or 36 or 37 or >= 40 and <= 45 or >= 51 and <= 54;

    internal static byte[] BuildItemsLine(int sequence, ushort text, QuestBattleTable.Row battle)
    {
        if (battle.Task != QuestBattleTable.Items.Task)
            throw new ArgumentOutOfRangeException(nameof(battle), "T1125's lines are quest 546's.");
        return IsItemsInstructorLine(text) ? QuestBattleCodec.BuildSpeech(sequence, text, QuestItemsCapf.Instructor.Object, battle)
            : IsItemsObjective(text) ? QuestBattleCodec.BuildText(sequence, 65, text, battle)
            : IsItemsBanner(text) ? QuestBattleCodec.BuildText(sequence, 0, text, battle)
            : throw new ArgumentOutOfRangeException(nameof(text), $"T1125#{text} is a name, a \"Temp\" or a line never sent.");
    }

    /// <summary>
    /// A line of 546 in the queue (objectives at their time, the rest paced), its speaker before it; false when the queue has no room.
    /// </summary>
    private bool ItemsText(TimeSpan due, ushort text, int sequence, Action<TimeSpan, int, List<byte[]>>? after = null)
    {
        if (_texts.Count >= ItemsTextRoom)
        {
            LessonTrace($"lesson (546): #{text} dropped ({_texts.Count} texts wait).");
            return false;
        }
        var packet = BuildItemsLine(sequence, text, _battle);
        _lessonLines[packet] = new LessonLine(text, After: after, Counted: false);
        Text(due, packet, paced: !IsItemsObjective(text));
        return true;
    }

    /// <summary>The lines still queued whose text <paramref name="which"/> takes are dropped (a step that ended).</summary>
    private void ItemsDropQueued(Func<ushort, bool> which)
    {
        foreach (var (packet, line) in _lessonLines.Where(pair => which(pair.Value.Text)).ToArray())
        {
            _texts.RemoveAll(item => ReferenceEquals(item.Packet, packet));
            _lessonLines.Remove(packet);
        }
    }

    /// <summary>
    /// 02:08's answer of 546: the player, event 31, the enemies' morale 0, the first squads, event 43; #1 and the opening's lines.
    /// </summary>
    private IReadOnlyList<byte[]> ItemsPlayerReady(int sequence)
    {
        var player = QuestItemsCapf.Player;
        var packets = new List<byte[]>
        {
            QuestBattleCodec.BuildParticipant(sequence, 0, player.Object, TutorialStageCodec.InitialHealth, player.X, player.Z, player.Heading,
                TutorialStageCodec.PlayerRole),
            TutorialStageCodec.BuildLocalActorAuthorization(sequence),
        };
        // The squads' morale 0 before the first event 29, as 574's squads (QuestMissionRuntime.Morale.cs).
        SetEnemyMorale(sequence, packets, QuestPhase.Troops);
        _itemsCarriers = ChestCarriers.Of(1, ChestCarriers.Quest546);
        foreach (var row in QuestItemsCapf.Squads)
            _itemsPendingSquads.Enqueue(row);
        ItemsReinforce(sequence, packets, activate: false);
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        ItemsText(TimeSpan.Zero, ItemsCrateObjective, sequence);
        var at = ItemsFirstLineDelay;
        foreach (var text in ItemsOpeningLines)
        {
            ItemsText(at, text, sequence);
            at += ItemsLineSpacing;
        }
        _itemsReminderDue = ItemsFirstReminder;
        LessonTrace($"lesson (546): the player at ({player.X}, {player.Z}), {_itemsSquadsOut} squads on the field; #1, #0, #11, #12, #45, #13, #14, #15.");
        return packets;
    }

    /// <summary>Where 546's player comes back: the base's centre (12, 12), the base being the player's (side 2).</summary>
    private static QuestBattleCapf.Row ItemsReturnPlace => new(QuestItemsCapf.Player.Object, QuestItemsCapf.Player.Prototype, QuestItemsCapf.BaseCentreX,
        QuestItemsCapf.BaseCentreZ, 4);

    /// <summary>
    /// The squads waiting, while fewer than <see cref="ItemsSquadsAtOnce"/> stand; the training officers' roles stay free until they came.
    /// </summary>
    private void ItemsReinforce(int sequence, List<byte[]> packets, bool activate = true)
    {
        if (Ending != QuestEnding.None)
            return;
        var reserve = _itemsOfficersOut ? 0 : QuestItemsCapf.TrainingOfficers.Length * QuestBattleCapf.Members;
        var fielded = false;
        while (_itemsPendingSquads.Count > 0 && _itemsSquadsOut < ItemsSquadsAtOnce &&
               _freeRoles.Count + FallenCount() >= QuestBattleCapf.Members + reserve)
        {
            FieldOne(sequence, packets, _itemsPendingSquads.Dequeue(), QuestPhase.Troops);
            _itemsSquadsOut++;
            fielded = true;
        }
        if (fielded && activate)
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>
    /// Client event 19 of the player's own role on a crate or a pot of 713: event 46 (once an object) and its content (event 41); any other
    /// role, object or moment gets nothing.
    /// </summary>
    internal bool TrySceneHit(byte role, byte sceneObject, int sequence, List<byte[]> packets)
    {
        // A Courtyard quest: a hit on a tower of its tower bases (QuestMissionRuntime.CourtyardTowers.cs); nothing on anything else.
        if (IsCourtyard)
            return CourtyardSceneHit(role, sceneObject, sequence, packets);
        if (!IsItems || !_begun || Terminal || Ending != QuestEnding.None || role != TutorialStageCodec.PlayerRole || _fellAt is not null)
            return false;
        var crate = Array.FindIndex(QuestItemsCapf.Crates, item => item.SceneObject == sceneObject);
        if (crate >= 0)
        {
            if (_itemsCrateBroken[crate])
                return false;
            _itemsCrateBroken[crate] = true;
            packets.Add(BuildSceneBreak(sequence, sceneObject, ItemsBreaker));
            var place = QuestItemsCapf.Crates[crate];
            var now = Elapsed;
            switch (++_itemsCratesBroken)
            {
                case 1:
                    SpawnCrateItem(MeatbunKind, place.X, place.Z, now, sequence, packets);
                    ItemsText(now, ItemsMeatbunLine, sequence);
                    break;
                case 2:
                    SpawnCrateItem(SealKind, place.X, place.Z, now, sequence, packets);
                    ItemsText(now, ItemsSealLine, sequence);
                    ItemsText(now, ItemsSealAfter, sequence);
                    break;
                default:
                    // The pouch must lie on the field: with no free slot it waits for one (ItemsPoll).
                    if (SpawnCrateItem(PouchKind, place.X, place.Z, now, sequence, packets))
                        _itemsPouchDown = true;
                    else
                        _itemsPendingDrops.Enqueue((PouchKind, place.X, place.Z));
                    break;
            }
            LessonTrace($"lesson (546): crate {sceneObject} broken ({_itemsCratesBroken} of 3) at {now.TotalSeconds:0.0} s.");
            return true;
        }
        var pot = Array.FindIndex(QuestItemsCapf.Pots, item => item.SceneObject == sceneObject);
        if (pot < 0 || _itemsPotBroken[pot])
            return false;
        _itemsPotBroken[pot] = true;
        packets.Add(BuildSceneBreak(sequence, sceneObject, ItemsBreaker));
        var roll = PotRoll(2);
        if (roll is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(PotRoll), roll, "A pot's roll is 0 or 1.");
        if (roll == 0)
            _items.TrySpawn(RetailItemDrops.BunKind, QuestItemsCapf.Pots[pot].X, QuestItemsCapf.Pots[pot].Z, Elapsed, sequence, packets);
        return true;
    }

    private bool SpawnCrateItem(byte kind, int x, int z, TimeSpan now, int sequence, List<byte[]> packets) =>
        _items.TrySpawnCrate(kind, x, z, now, sequence, packets);

    /// <summary>Event 46: the scene object 8 bits, the destroyer 10 bits (an object up to 0x2FF).</summary>
    internal static byte[] BuildSceneBreak(int sequence, byte sceneObject, ushort destroyer)
    {
        if (destroyer > 0x2FF)
            throw new ArgumentOutOfRangeException(nameof(destroyer), "Event 46's destroyer is an object up to 0x2FF.");
        var packet = new byte[7 + 4];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        foreach (var (value, bits) in new (uint Value, int Bits)[] { (46, 7), (sceneObject, 8), (destroyer, 10), (0, 7) })
            for (var bit = 0; bit < bits; bit++, cursor++)
                if (((value >> bit) & 1) != 0)
                    packet[7 + (cursor >> 3)] |= (byte)(1 << (cursor & 7));
        return packet;
    }

    /// <summary>A pickup of 546 the client was answered (event 42): the meat bun's Life, the Seal's gauge, the pouch, the boxes.</summary>
    private void ItemsAfterPickup(byte kind, int sequence, List<byte[]> packets)
    {
        if (IsClientPickupStrip(kind))
            _textFree = (_textFree > Elapsed ? _textFree : Elapsed) + TextTime;
        switch (kind)
        {
            case MeatbunKind when _life[TutorialStageCodec.PlayerRole] > 0:
                _life[TutorialStageCodec.PlayerRole] = (ushort)Math.Min(TutorialStageCodec.InitialHealth, _life[TutorialStageCodec.PlayerRole] +
                    PveDamage.ToServer(MeatbunLife, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum));
                break;
            case SealKind:
                // The client fills its gauge itself and drains none for 600 ticks; the model too, its event 38 at the answer's end.
                _pveMusou?.Refill(SealTicks);
                break;
            case PouchKind:
                ItemsPouchTaken = true;
                _itemsPouchDown = false;
                ItemsPouchFound(sequence, packets);
                break;
            case RetailItemDrops.WeaponChestKind or RetailItemDrops.GearChestKind:
                ItemsBoxTaken(kind, sequence);
                break;
        }
    }

    internal static bool IsClientPickupStrip(byte kind) => kind is >= 1 and <= 14;

    /// <summary>The pouch taken: the training officers, the lesson of the boxes; the opening's lines still queued dropped.</summary>
    private void ItemsPouchFound(int sequence, List<byte[]> packets)
    {
        if (ItemsStep != QuestItemsStep.Crates || Ending != QuestEnding.None)
            return;
        ItemsStep = QuestItemsStep.Officers;
        ItemsDropQueued(text => ItemsOpeningLines.Contains(text) || text is ItemsCrateReminder or ItemsPouchReminder);
        foreach (var row in QuestItemsCapf.TrainingOfficers)
            FieldOne(sequence, packets, row, QuestPhase.Officers);
        _itemsOfficersOut = true;
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        var now = Elapsed;
        _itemsReminderDue = null;
        for (var index = 0; index < ItemsPouchLines.Length; index++)
        {
            var text = ItemsPouchLines[index];
            var last = index == ItemsPouchLines.Length - 1;
            ItemsText(now, text, sequence, (sent, seq, answer) =>
            {
                if (text == ItemsObjectiveAfterLine && ItemsText(sent + ItemsOfficersObjectiveDelay, ItemsOfficersObjective, seq,
                        (_, _, _) => _itemsObjectiveDue = null))
                    _itemsObjectiveDue = sent + ItemsOfficersObjectiveDelay;
                ItemsObjectiveCatchUp(seq, answer);
                if (last)
                {
                    ItemsText(sent, ItemsOfficersBanner, seq);
                    _itemsReminderDue = sent + ItemsReminderEvery;
                }
            });
        }
        LessonTrace($"lesson (546): the leather pouch at {now.TotalSeconds:0.0} s: the training officers 267..270 on the field; #16 .. #20, #47, #21 .. #25, then #2.");
    }

    /// <summary>Right after a pouch line went.</summary>
    private void ItemsObjectiveCatchUp(int sequence, List<byte[]> answer)
    {
        if (_itemsObjectiveDue is not { } due || due > Elapsed || due >= _textFree)
            return;
        ItemsDropQueued(text => text == ItemsOfficersObjective);
        _itemsObjectiveDue = null;
        answer.Add(BuildItemsLine(sequence, ItemsOfficersObjective, _battle));
        LessonSent.Add(ItemsOfficersObjective);
    }

    /// <summary>A box taken: #27 / #28 for the first, the goal for the second.</summary>
    private void ItemsBoxTaken(byte kind, int sequence)
    {
        if (Ending != QuestEnding.None)
            return;
        if (kind == RetailItemDrops.WeaponChestKind)
            ItemsWeaponTaken = true;
        else
            ItemsGearTaken = true;
        _itemsBoxes++;
        var now = Elapsed;
        LessonTrace($"lesson (546): the {(kind == RetailItemDrops.WeaponChestKind ? "weapon" : "gear")} box taken at {now.TotalSeconds:0.0} s ({_itemsBoxes} of 2).");
        if (ItemsWeaponTaken && ItemsGearTaken)
        {
            Reach(QuestEnding.Goal, sequence);
            return;
        }
        ItemsText(now, kind == RetailItemDrops.WeaponChestKind ? ItemsWeaponLine : ItemsGearLine, sequence);
    }

    /// <summary>The drop of a training officer of 546 (true: handled).</summary>
    private bool ItemsDrop(byte role, int x, int z, int sequence, List<byte[]> packets)
    {
        var authored = _objectOf[role];
        if (!QuestItemsCapf.IsTrainingOfficer(authored))
            return false;
        var now = Elapsed;
        var box = _itemsCarriers.Fell(authored);
        if (box != 0)
        {
            if (!_items.TrySpawn(box, x, z, now, sequence, packets))
                _itemsPendingDrops.Enqueue((box, x, z));
            LessonTrace($"lesson (546): the training officer {authored} fell at {now.TotalSeconds:0.0} s: the {(box == RetailItemDrops.WeaponChestKind ? "weapon" : "gear")} box.");
            return true;
        }
        for (var bun = 0; bun < RetailItemDrops.OfficerBuns; bun++)
            _items.TrySpawn(RetailItemDrops.BunKind, Math.Clamp(x + (bun == 0 ? -RetailItemDrops.BunSpread : RetailItemDrops.BunSpread), 0, 39995), z, now, sequence, packets);
        if (!_itemsBunsSaid)
        {
            _itemsBunsSaid = true;
            ItemsText(now, ItemsBunsLine, sequence);
        }
        return true;
    }

    /// <summary>The place a fallen body of 546 drops at: its last reported place, else its CAPF place (× 50).</summary>
    private (int X, int Z) ItemsPlaceOf(byte role)
    {
        if (_placed[role])
            return (_placeX[role], _placeZ[role]);
        UnplacedDrops++;
        var row = QuestItemsCapf.TryRow(_objectOf[role], out var authored) ? authored : QuestItemsCapf.Player;
        return (row.X * QuestBattleCodec.WorldPerCapf, row.Z * QuestBattleCodec.WorldPerCapf);
    }

    /// <summary>
    /// A body of 546 fell (after its K.O.): a squad's leader comes back <see cref="ItemsSquadReturn"/> later as the next waiting row.
    /// </summary>
    private void ItemsAfterKnockout(byte target)
    {
        if (Ending != QuestEnding.None || _member[target] || _phaseOf[target] != QuestPhase.Troops ||
            !QuestItemsCapf.TryRow(_objectOf[target], out var row) || QuestItemsCapf.IsTrainingOfficer(row.Object))
            return;
        _itemsSquadsOut--;
        _itemsReturns.Add((Elapsed + ItemsSquadReturn, row));
    }

    /// <summary>546's timers while the battle runs (from <see cref="Poll"/>, before the texts go).</summary>
    private void ItemsPoll(int sequence, TimeSpan now, List<byte[]> packets)
    {
        // A box or the pouch that found no free slot takes the first one free.
        for (var waiting = _itemsPendingDrops.Count; waiting > 0; waiting--)
        {
            var (kind, x, z) = _itemsPendingDrops.Dequeue();
            var spawned = kind == PouchKind ? _items.TrySpawnCrate(kind, x, z, now, sequence, packets) : _items.TrySpawn(kind, x, z, now, sequence, packets);
            if (!spawned)
                _itemsPendingDrops.Enqueue((kind, x, z));
            else if (kind == PouchKind)
                _itemsPouchDown = true;
        }
        if (Due(ref _itemsReminderDue, now))
        {
            if (ItemsStep == QuestItemsStep.Crates && !ItemsPouchTaken)
                ItemsText(now, _itemsPouchDown ? ItemsPouchReminder : ItemsCrateReminder, sequence);
            else if (ItemsStep == QuestItemsStep.Officers && !(ItemsWeaponTaken && ItemsGearTaken))
            {
                ItemsText(now, _itemsBoxReminderNext ? ItemsBoxesReminder : ItemsOfficerReminder, sequence);
                _itemsBoxReminderNext = !_itemsBoxReminderNext;
            }
            if (ItemsStep != QuestItemsStep.Done)
                _itemsReminderDue = now + ItemsReminderEvery;
        }
        var returned = false;
        for (var index = _itemsReturns.Count - 1; index >= 0; index--)
        {
            if (_itemsReturns[index].Due > now)
                continue;
            var row = _itemsReturns[index].Row;
            _itemsReturns.RemoveAt(index);
            // The group leaves whole: a member still standing goes first (event 33, no K.O.); the row waits at the end.
            for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
                if (_roleState[role] == RoleFielded && _objectOf[role] == row.Object && _phaseOf[role] == QuestPhase.Troops)
                    Release(sequence, packets, role);
            _itemsPendingSquads.Enqueue(row);
            returned = true;
        }
        if (returned)
            ItemsReinforce(sequence, packets);
    }

    /// <summary>The next moment of 546's timers; null while none waits.</summary>
    private TimeSpan? ItemsNextDue
    {
        get
        {
            if (!IsItems)
                return null;
            var next = _itemsReminderDue;
            foreach (var (due, _) in _itemsReturns)
                if (next is null || due < next)
                    next = due;
            // A drop that waits for a slot: the next flask's or meat bun's end frees one (BattleItemField.ServerLifetime).
            if (_itemsPendingDrops.Count > 0 && (next is null || Elapsed + TimeSpan.FromSeconds(1) < next))
                next = Elapsed + TimeSpan.FromSeconds(1);
            return next;
        }
    }

    /// <summary>
    /// 546's end: the second box (#30..#34, the banner #38) or the limit (the banner #39, #40); the grade after the last.
    /// </summary>
    private void ItemsReach(QuestEnding ending, TimeSpan now, int sequence)
    {
        ItemsStep = QuestItemsStep.Done;
        _itemsReminderDue = null;
        _itemsReturns.Clear();
        _itemsPendingSquads.Clear();
        Action<TimeSpan, int, List<byte[]>> grade = (at, _, _) => _terminalDue = at + TerminalWait;
        if (ending == QuestEnding.Goal)
        {
            foreach (var text in ItemsBothLines)
                ItemsText(now, text, sequence);
            if (!ItemsText(now, ItemsAccomplished, sequence, after: grade))
                _terminalDue = now + TerminalWait;
        }
        else
        {
            ItemsText(now, ItemsTimeUpBanner, sequence);
            // The closing lines always reach the grade: without room for the last line the grade goes after the client's pace.
            if (!ItemsText(now, ItemsTimeUpLine, sequence, after: grade))
                _terminalDue = now + 2 * TerminalWait;
        }
        LessonTrace($"lesson (546): the end ({ending}) at {now.TotalSeconds:0.0} s: the pouch {(ItemsPouchTaken ? "taken" : "not taken")}, the weapon box " +
            $"{(ItemsWeaponTaken ? "taken" : "not taken")}, the gear box {(ItemsGearTaken ? "taken" : "not taken")}.");
    }

    /// <summary>546's grade: S for the second box, A for the limit.</summary>
    private byte ItemsEvaluation => Ending switch
    {
        QuestEnding.Goal => TutorialRetailGrade.S,
        QuestEnding.TimeUp => TutorialRetailGrade.A,
        _ => 0,
    };

    /// <summary>
    /// A body's client maximum at its team's morale: 546's training officers (team 1, objects 256..511) keep the reset 2.
    /// </summary>
    private ushort AtMoraleOf(byte role, ushort maximum) =>
        IsItems && role is >= FirstEnemyRole and <= LastEnemyRole && _objectOf[role] is >= 256 and <= 511
            ? checked((ushort)TutorialRetailWaves.MaximumAt(TutorialRetailWaves.CaptainMorale, maximum))
            : AtEnemyMorale(maximum);
}
