using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The step of quest 545's lesson (<see cref="QuestMissionRuntime.BasesStep"/>).</summary>
internal enum QuestBasesStep : byte
{
    Fall,

    /// <summary>The first return in the base: #26, #10, #11, #12, #30, #31, #32, then #1 and #33.</summary>
    Urns,

    Southeast,

    Capture,

    /// <summary>The base taken back (event 6 to team 0) or the time limit: the closing lines.</summary>
    Done,
}

internal sealed partial class QuestMissionRuntime
{
    internal const ushort BasesOpeningLine = 0, BasesSoutheastObjective = 1, BasesCaptureObjective = 2, BasesFallBanner = 9, BasesFallLast = 8,
        BasesCaptureLine = 13, BasesLostBanner = 14, BasesCaptainsLine = 15, BasesCaptainsBanner = 16, BasesClosingFirst = 17, BasesClosingSecond = 18,
        BasesScoldFirst = 19, BasesScoldSecond = 20, BasesTimeUpLine = 21, BasesFallObjective = 25, BasesUrnsFirst = 26, BasesScoldBanner = 27,
        BasesTimeUpBanner = 28, BasesCompleteBanner = 29, BasesComeOutside = 32, BasesSoutheastBanner = 33, BasesCaptureBanner = 34, BasesReminder = 35;

    /// <summary>The ruler's #0 after 02:08.</summary>
    internal static readonly TimeSpan BasesFirstLineDelay = TimeSpan.FromSeconds(4);

    /// <summary>#26 after the first return.</summary>
    internal static readonly TimeSpan UrnsAfterReturn = TimeSpan.FromSeconds(3);

    /// <summary>The objective #1 after #32 was sent.</summary>
    internal static readonly TimeSpan SoutheastObjectiveDelay = TimeSpan.FromSeconds(2.5);

    /// <summary>The authored distance from the base's centre, outside its walls, that brings #2.</summary>
    internal const int SoutheastDistance = 60;

    /// <summary>#2 this long after #1 when the place has not brought it.</summary>
    internal static readonly TimeSpan SoutheastFallback = TimeSpan.FromSeconds(60);

    /// <summary>The reminder #35 after #1 while #2 has not come.</summary>
    internal static readonly TimeSpan ReminderAfter = TimeSpan.FromSeconds(43);

    /// <summary>The base falls this long after #2.</summary>
    internal static readonly TimeSpan BaseFallsAfter = TimeSpan.FromSeconds(5);

    /// <summary>The ruler's #17 after the base was taken.</summary>
    internal static readonly TimeSpan ClosingAfter = TimeSpan.FromSeconds(3);

    internal static readonly TimeSpan SquadReturn = TimeSpan.FromSeconds(40);

    /// <summary>The squads #2 fields, the first of the CAPF's thirty (the 125 roles hold the officers and the garrison's 45 too).</summary>
    internal const int SquadsAtOnce = 12;

    /// <summary>Event 30's count is 14 bits (the 545 squads come back, so the count is not bounded by the authored bodies).</summary>
    internal const ushort BasesKnockoutMaximum = (1 << 14) - 1;

    private readonly Queue<QuestBattleCapf.Row> _basesPendingSquads = new();
    private readonly List<(TimeSpan Due, QuestBattleCapf.Row Row)> _basesReturns = [];
    private readonly byte[] _basesGarrisonRole = new byte[QuestBasesCapf.Garrison.Length];
    private int _basesNextOfficer, _basesSquadsOut, _basesCaptainsDown;
    private bool _basesScolded, _basesReminderSent, _basesGarrisonOut, _basesLost, _basesCaptainsAwaited, _basesCaptainsSent;
    private TimeSpan? _basesSoutheastFrom, _basesReminderDue, _basesSoutheastDue, _basesLossDue;

    /// <summary>Whether the ruler's #15 and the banner #16 were sent (the player's place inside the walls after #14).</summary>
    internal bool BasesCaptainsSent => _basesCaptainsSent;

    /// <summary>Whether this is quest 545's battle.</summary>
    internal bool IsBases => _battle.Task == QuestBattleTable.Bases.Task;

    /// <summary>The step of 545's lesson now.</summary>
    internal QuestBasesStep BasesStep { get; private set; } = QuestBasesStep.Fall;

    /// <summary>Whether the scolding (#19, #20, #27) was given: the grade is one step lower.</summary>
    internal bool BasesScolded => _basesScolded;

    /// <summary>Whether event 6 gave the base to the enemies (#14).</summary>
    internal bool BasesLost => _basesLost;

    /// <summary>The captains' leaders fallen (four take the base back).</summary>
    internal int BasesCaptainsDown => _basesCaptainsDown;

    /// <summary>The garrison's roles once it took the field (unit order of <see cref="QuestBasesCapf.Garrison"/>); 0 before.</summary>
    internal IReadOnlyList<byte> BasesGarrisonRoles => _basesGarrisonRole;

    /// <summary>The squads standing (their leaders up) and waiting to come.</summary>
    internal (int Out, int Pending, int Returning) BasesSquads => (_basesSquadsOut, _basesPendingSquads.Count, _basesReturns.Count);

    internal static bool IsBasesRulerLine(ushort text) => text is 0 or >= 5 and <= 8 or >= 10 and <= 13 or 15 or >= 17 and <= 21 or 26 or >= 30 and <= 32 or 35;

    internal static bool IsBasesObjective(ushort text) => text is 1 or 2 or 25;

    internal static bool IsBasesBanner(ushort text) => text is 9 or 14 or 16 or 27 or 28 or 29 or 33 or 34;

    internal static byte[] BuildBasesLine(int sequence, ushort text, QuestBattleTable.Row battle)
    {
        if (battle.Task != QuestBattleTable.Bases.Task)
            throw new ArgumentOutOfRangeException(nameof(battle), "T1123's lines are quest 545's.");
        if (text is 22 or 23)
            throw new ArgumentOutOfRangeException(nameof(text), $"T1123#{text} is never sent.");
        return IsBasesRulerLine(text) ? QuestBattleCodec.BuildSpeech(sequence, text, QuestBasesCapf.Ruler.Object, battle)
            : IsBasesObjective(text) ? QuestBattleCodec.BuildText(sequence, 65, text, battle)
            : IsBasesBanner(text) ? QuestBattleCodec.BuildText(sequence, 0, text, battle)
            : throw new ArgumentOutOfRangeException(nameof(text), $"T1123#{text} is a name or a spare, never a line.");
    }

    /// <summary>
    /// A line of 545 in the queue (objectives at their time, the rest paced), its speaker before it and <paramref name="after"/> after it.
    /// </summary>
    private void BasesText(TimeSpan due, ushort text, int sequence, Action<TimeSpan, int, List<byte[]>>? after = null, Action<int, List<byte[]>>? before = null)
    {
        var packet = BuildBasesLine(sequence, text, _battle);
        _lessonLines[packet] = new LessonLine(text, before, after, Counted: false);
        Text(due, packet, paced: !IsBasesObjective(text));
    }

    /// <summary>
    /// 02:08's answer of 545: the player, event 31, the officer 516 and its group, event 43; the objective #25 and the fall lesson.
    /// </summary>
    private IReadOnlyList<byte[]> BasesPlayerReady(int sequence)
    {
        var player = QuestBasesCapf.Player;
        var packets = new List<byte[]>
        {
            QuestBattleCodec.BuildParticipant(sequence, 0, player.Object, TutorialStageCodec.InitialHealth, player.X, player.Z, player.Heading,
                TutorialStageCodec.PlayerRole),
            TutorialStageCodec.BuildLocalActorAuthorization(sequence),
        };
        // The officers' morale 2 is the client's reset (no command 89: at 0 their maximum of 1 would be 0).
        SetEnemyMorale(sequence, packets, QuestPhase.Officers);
        FieldOne(sequence, packets, QuestBasesCapf.FirstOfficer, QuestPhase.Officers);
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        BasesText(TimeSpan.Zero, BasesFallObjective, sequence);
        BasesText(BasesFirstLineDelay, BasesOpeningLine, sequence);
        foreach (var text in new ushort[] { 5, 6, 7, BasesFallBanner, BasesFallLast })
            BasesText(BasesFirstLineDelay, text, sequence);
        LessonTrace($"lesson (545): the player at ({player.X}, {player.Z}), the officer {QuestBasesCapf.FirstOfficer.Object} on the field; #25, #0, #5, #6, #7, #9, #8.");
        return packets;
    }

    /// <summary>Where 545's player comes back: the base's centre while the base is the player's, else the start.</summary>
    private QuestBattleCapf.Row BasesReturnPlace => _basesLost ? QuestBasesCapf.Player : new QuestBattleCapf.Row(QuestBasesCapf.Player.Object,
        QuestBasesCapf.Player.Prototype, QuestBasesCapf.BaseCentreX, QuestBasesCapf.BaseCentreZ, 4);

    /// <summary>The player came back (event 28): the first return in the base brings the urns' lesson.</summary>
    private void BasesAfterReturn(int sequence)
    {
        if (BasesStep != QuestBasesStep.Fall || Ending != QuestEnding.None)
            return;
        BasesStep = QuestBasesStep.Urns;
        var at = Elapsed + UrnsAfterReturn;
        foreach (var text in new ushort[] { BasesUrnsFirst, 10, 11, 12, 30, 31 })
            BasesText(at, text, sequence);
        BasesText(at, BasesComeOutside, sequence, after: (sent, seq, _) =>
        {
            BasesText(sent + SoutheastObjectiveDelay, BasesSoutheastObjective, seq, after: (shown, _, _) =>
            {
                BasesStep = QuestBasesStep.Southeast;
                _basesSoutheastFrom = shown;
                _basesReminderDue = shown + ReminderAfter;
                _basesSoutheastDue = shown + SoutheastFallback;
                LessonTrace($"lesson (545): #1 at {shown.TotalSeconds:0.0} s; #2 by the place (≥ {SoutheastDistance} from the base's centre) or at {(shown + SoutheastFallback).TotalSeconds:0.0} s.");
            });
            BasesText(sent + SoutheastObjectiveDelay, BasesSoutheastBanner, seq);
        });
        LessonTrace($"lesson (545): the first return in the base at {Elapsed.TotalSeconds:0.0} s: #26, #10, #11, #12, #30, #31, #32.");
    }

    /// <summary>A body of 545 fell (after its K.O.): the scolding, the captains, the squads' return.</summary>
    private void BasesAfterKnockout(byte target, int sequence, List<byte[]> packets)
    {
        if (Ending != QuestEnding.None || _member[target])
            return;
        var now = Elapsed;
        var prototype = _prototypeOf[target];
        var authored = _objectOf[target];
        if (_phaseOf[target] == QuestPhase.Garrison)
        {
            if (QuestBasesCapf.Garrison.Any(unit => unit.Captain && unit.Row.Object == authored) && ++_basesCaptainsDown == QuestBasesCapf.Garrison.Count(unit => unit.Captain))
                BasesTaken(sequence, packets);
            return;
        }
        if (prototype is >= 42 and <= 49)
        {
            // An officer felled before the player's first fall: the scolding once, and the next officer to fall to.
            if (Withdrawals == 0 && BasesStep == QuestBasesStep.Fall)
            {
                if (!_basesScolded)
                {
                    _basesScolded = true;
                    BasesText(now, BasesScoldFirst, sequence);
                    BasesText(now, BasesScoldSecond, sequence);
                    BasesText(now, BasesScoldBanner, sequence);
                    LessonTrace($"lesson (545): the officer {authored} felled before the first fall at {now.TotalSeconds:0.0} s: #19, #20, #27, the grade one step lower.");
                }
                if (!OfficerStanding() && _basesNextOfficer < QuestBasesCapf.Officers.Length)
                {
                    var next = QuestBasesCapf.Officers[_basesNextOfficer++];
                    FieldOne(sequence, packets, next, QuestPhase.Officers);
                    packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
                    LessonTrace($"lesson (545): the officer {next.Object} (prototype {next.Prototype}) takes the field at ({next.X}, {next.Z}).");
                }
            }
            return;
        }
        if (_phaseOf[target] == QuestPhase.Troops && QuestBasesCapf.TryRow(authored, out var row))
        {
            _basesSquadsOut--;
            _basesReturns.Add((now + SquadReturn, row));
        }
    }

    private bool OfficerStanding()
    {
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && !_member[role] && _prototypeOf[role] is >= 42 and <= 49)
                return true;
        return false;
    }

    /// <summary>The four captains fell: event 6 to team 0, the rest of the garrison leaves, Occupy 1, the end.</summary>
    private void BasesTaken(int sequence, List<byte[]> packets)
    {
        packets.Add(CampaignBattleCodec.BuildBaseState(sequence, QuestBasesCapf.BaseIndex, QuestBasesCapf.OwnState, QuestBasesCapf.Player.Object, 0));
        // The old garrison leaves with the base: event 33 for its bodies still held.
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] != RoleFree && _phaseOf[role] == QuestPhase.Garrison)
                Release(sequence, packets, role);
        Occupied = 1;
        LessonTrace($"lesson (545): the four captains fell at {Elapsed.TotalSeconds:0.0} s: event 6 base {QuestBasesCapf.BaseIndex} to team 0, Occupy 1.");
        Reach(QuestEnding.Goal, sequence);
    }

    /// <summary>545's timers while the battle runs (from <see cref="Poll"/>, before the texts go).</summary>
    private void BasesPoll(int sequence, TimeSpan now, List<byte[]> packets)
    {
        if (BasesStep == QuestBasesStep.Southeast)
        {
            var reached = _placed[TutorialStageCodec.PlayerRole] && Reached(_placeX[TutorialStageCodec.PlayerRole], _placeZ[TutorialStageCodec.PlayerRole]);
            if (reached || Due(ref _basesSoutheastDue, now))
                BasesCapture(sequence, packets, now, reached ? "the player's place" : "the fallback");
            else if (!_basesReminderSent && Due(ref _basesReminderDue, now))
            {
                _basesReminderSent = true;
                BasesText(now, BasesReminder, sequence);
            }
        }
        if (Due(ref _basesLossDue, now))
            BasesText(now, BasesLostBanner, sequence, before: (seq, sent) => BaseLost(seq, sent));
        if (_basesCaptainsAwaited && _placed[TutorialStageCodec.PlayerRole] && InBase(_placeX[TutorialStageCodec.PlayerRole], _placeZ[TutorialStageCodec.PlayerRole]))
        {
            _basesCaptainsAwaited = false;
            _basesCaptainsSent = true;
            BasesText(now, BasesCaptainsLine, sequence);
            BasesText(now, BasesCaptainsBanner, sequence);
            LessonTrace($"lesson (545): #15 by the player's place inside the walls at {now.TotalSeconds:0.0} s.");
        }
        var returned = false;
        for (var index = _basesReturns.Count - 1; index >= 0; index--)
        {
            if (_basesReturns[index].Due > now)
                continue;
            var row = _basesReturns[index].Row;
            _basesReturns.RemoveAt(index);
            // The group comes back whole: a member still standing leaves first (event 33, no K.O.).
            for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
                if (_roleState[role] == RoleFielded && _objectOf[role] == row.Object && _phaseOf[role] == QuestPhase.Troops)
                    Release(sequence, packets, role);
            _basesPendingSquads.Enqueue(row);
            returned = true;
        }
        if (returned || BasesStep == QuestBasesStep.Capture)
            BasesReinforce(sequence, packets);
    }

    /// <summary>The player's reported place (action units, CAPF × 50) outside the walls and far enough from the base's centre.</summary>
    internal static bool Reached(ushort x, ushort z)
    {
        var capfX = x / QuestBattleCodec.WorldPerCapf;
        var capfZ = z / QuestBattleCodec.WorldPerCapf;
        var dx = capfX - QuestBasesCapf.BaseCentreX;
        var dz = capfZ - QuestBasesCapf.BaseCentreZ;
        return !QuestBasesCapf.InsideWalls(capfX, capfZ) && dx * dx + dz * dz >= SoutheastDistance * SoutheastDistance;
    }

    /// <summary>
    /// The player's reported place (action units, CAPF × 50) inside the base's walls (CAPF 100..150): brings #15 after #14.
    /// </summary>
    internal static bool InBase(ushort x, ushort z) => QuestBasesCapf.InsideWalls(x / QuestBattleCodec.WorldPerCapf, z / QuestBattleCodec.WorldPerCapf);

    /// <summary>#2 with #13 and the squads; the base's loss <see cref="BaseFallsAfter"/> later.</summary>
    private void BasesCapture(int sequence, List<byte[]> packets, TimeSpan now, string by)
    {
        BasesStep = QuestBasesStep.Capture;
        _basesReminderDue = _basesSoutheastDue = null;
        BasesText(now, BasesCaptureObjective, sequence);
        BasesText(now, BasesCaptureLine, sequence);
        foreach (var row in QuestBasesCapf.Squads.Take(SquadsAtOnce))
            _basesPendingSquads.Enqueue(row);
        BasesReinforce(sequence, packets);
        _basesLossDue = now + BaseFallsAfter;
        LessonTrace($"lesson (545): #2 by {by} at {now.TotalSeconds:0.0} s ({(_basesSoutheastFrom is { } from ? (now - from).TotalSeconds : 0):0.0} s after #1); " +
            $"{_basesSquadsOut} squads on the field.");
    }

    /// <summary>Right before #14: event 6 (the base to the neutrals) and the captain base's garrison (event 29 each, event 43).</summary>
    private void BaseLost(int sequence, List<byte[]> packets)
    {
        if (_basesLost)
            return;
        _basesLost = true;
        packets.Add(CampaignBattleCodec.BuildBaseState(sequence, QuestBasesCapf.BaseIndex, QuestBasesCapf.EnemyState, QuestBasesCapf.FirstOfficer.Object, 0));
        for (var unit = 0; unit < QuestBasesCapf.Garrison.Length; unit++)
        {
            var row = QuestBasesCapf.Garrison[unit].Row;
            FieldOne(sequence, packets, row, QuestPhase.Garrison);
            _basesGarrisonRole[unit] = RoleOfLeader(row.Object);
        }
        _basesGarrisonOut = true;
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        var at = Elapsed;
        BasesText(at, BasesCaptureBanner, sequence);
        _basesCaptainsAwaited = true;
        LessonTrace($"lesson (545): #14 at {at.TotalSeconds:0.0} s: event 6 base {QuestBasesCapf.BaseIndex} to the neutrals, the garrison on the field " +
            $"(roles {string.Join(" ", _basesGarrisonRole)}); #15 by the place inside the walls.");
    }

    private byte RoleOfLeader(ushort authored)
    {
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && !_member[role] && _objectOf[role] == authored)
                return role;
        return 0;
    }

    /// <summary>
    /// The squads waiting, while fewer than <see cref="SquadsAtOnce"/> stand and the garrison's roles stay free until it came.
    /// </summary>
    private void BasesReinforce(int sequence, List<byte[]> packets)
    {
        if (Ending != QuestEnding.None)
            return;
        var reserve = _basesGarrisonOut ? 0 : QuestBasesCapf.Garrison.Length * QuestBattleCapf.Members;
        var fielded = false;
        while (_basesPendingSquads.Count > 0 && _basesSquadsOut < SquadsAtOnce &&
               _freeRoles.Count + FallenCount() >= QuestBattleCapf.Members + reserve)
        {
            FieldOne(sequence, packets, _basesPendingSquads.Dequeue(), QuestPhase.Troops);
            _basesSquadsOut++;
            fielded = true;
        }
        if (fielded)
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>The next moment of 545's timers; null while none waits.</summary>
    private TimeSpan? BasesNextDue
    {
        get
        {
            if (!IsBases)
                return null;
            TimeSpan? next = null;
            foreach (var due in new[] { _basesReminderDue, _basesSoutheastDue, _basesLossDue })
                if (due is { } at && (next is null || at < next))
                    next = at;
            foreach (var (due, _) in _basesReturns)
                if (next is null || due < next)
                    next = due;
            return next;
        }
    }

    /// <summary>
    /// 545's end: the base taken (#17, #18, the banner #29) or the limit (#21, the banner #28); the grade after the banner.
    /// </summary>
    private void BasesReach(QuestEnding ending, TimeSpan now, int sequence)
    {
        BasesStep = QuestBasesStep.Done;
        _basesReminderDue = _basesSoutheastDue = _basesLossDue = null;
        _basesCaptainsAwaited = false;
        _basesReturns.Clear();
        _basesPendingSquads.Clear();
        Action<TimeSpan, int, List<byte[]>> grade = (at, _, _) => _terminalDue = at + TerminalWait;
        if (ending == QuestEnding.Goal)
        {
            BasesText(now + ClosingAfter, BasesClosingFirst, sequence);
            BasesText(now + ClosingAfter, BasesClosingSecond, sequence);
            BasesText(now + ClosingAfter, BasesCompleteBanner, sequence, after: grade);
        }
        else
        {
            BasesText(now, BasesTimeUpLine, sequence);
            BasesText(now, BasesTimeUpBanner, sequence, after: grade);
        }
    }

    /// <summary>545's grade: S for the base taken, A for the limit, one step lower after the scolding.</summary>
    private byte BasesEvaluation => Ending switch
    {
        QuestEnding.Goal => (byte)(TutorialRetailGrade.S - (_basesScolded ? 1 : 0)),
        QuestEnding.TimeUp => (byte)(TutorialRetailGrade.A - (_basesScolded ? 1 : 0)),
        _ => 0,
    };
}
