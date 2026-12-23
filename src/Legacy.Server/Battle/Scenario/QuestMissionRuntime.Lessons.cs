using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The step of quest 574's lesson (<see cref="QuestMissionRuntime.Lesson"/>): the one source of the phases' triggers.</summary>
internal enum QuestLesson : byte
{
    /// <summary>The ten opening squads (#0, #79 at 02:08).</summary>
    Opening,

    /// <summary>The ruler's first lesson (#59, #1..#8, objective #50) after the last opening body fell; no enemy on the field.</summary>
    FirstLesson,

    /// <summary>The officers' formations stand; the lesson waits for an Attack Upgrade (#9).</summary>
    AttackAwait,

    /// <summary>
    /// The Attack Upgrade (or the Combo Upgrade of the wrong way) was applied; the Combo lesson waits for Combo Upgrades.
    /// </summary>
    ComboAwait,

    /// <summary>Combo level 3: #71, #25..#27, the commander, #29..#31.</summary>
    LevelThree,

    Hundreds,
}

/// <summary>
/// Quest 574's lesson under <see cref="Configuration.ProgressionTestingRule.Retail"/>: the ruler teaches the flasks while the battle runs,
/// and the phases follow the lesson, not fixed timers.
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>The ruler's role when he takes the field to speak (126 is the commander's).</summary>
    internal const byte RulerRole = 127;

    internal const ushort RulerOpeningLine = 59, FirstLessonLast = 8, AttackBanner = 9, AttackObjective = 50, AttackDoneBanner = 69,
        ComboObjective = 51, LevelObjective = 52, ComboDoneBanner = 70, LevelThreeBanner = 71, ClosingLine = 36;

    /// <summary>The ruler's first lines after the last opening body fell.</summary>
    internal static readonly TimeSpan FirstLessonDelay = TimeSpan.FromSeconds(1);

    /// <summary>The officers after #8 was sent.</summary>
    internal static readonly TimeSpan OfficersAfterLesson = TimeSpan.FromSeconds(2.8);

    /// <summary>The second #9 after the first while no Attack Upgrade came.</summary>
    internal static readonly TimeSpan NineAgainWait = TimeSpan.FromSeconds(36);

    /// <summary>The objective #51 after #69.</summary>
    internal static readonly TimeSpan ComboObjectiveDelay = TimeSpan.FromSeconds(4);

    /// <summary>The thirty squads and the objective #52 after #20 on the wrong way.</summary>
    internal static readonly TimeSpan WrongWaveAfter = TimeSpan.FromSeconds(3);

    /// <summary>The commander after #26 was sent.</summary>
    internal static readonly TimeSpan CommanderAfterLine = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// A chain of the lesson's lines; at most this many chains wait behind the one in the queue (a scolding beyond is dropped).
    /// </summary>
    internal const int LessonChainsWaiting = 8;

    /// <summary>One line of a chain.</summary>
    private sealed record LessonLine(ushort Text, Action<int, List<byte[]>>? Before = null, Action<TimeSpan, int, List<byte[]>>? After = null,
        TimeSpan Delay = default, bool Counted = true);

    private readonly Dictionary<byte[], LessonLine> _lessonLines = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<(string Name, LessonLine[] Lines)> _lessonChains = new();
    private int _lessonPending, _lessonSequence;
    private bool _rulerOut, _attackUsed, _wrongWay, _comboLessonGiven, _troopsReleased, _scoldWaiting;
    private TimeSpan? _nineAgainDue, _wrongWaveDue;
    private int _lessonLines_;

    /// <summary>The lesson's step now.</summary>
    internal QuestLesson Lesson { get; private set; } = QuestLesson.Opening;

    /// <summary>Whether the ruler took the field to speak (event 29 for object 2).</summary>
    internal bool RulerOnField => _rulerOut;

    /// <summary>Whether the thirty squads were released (by the lesson or the fallback).</summary>
    internal bool TroopsReleased => _troopsReleased;

    /// <summary>The lesson's lines sent so far.</summary>
    internal List<ushort> LessonSent { get; } = [];

    /// <summary>
    /// Whether the officers still standing may withdraw: only while no Attack Upgrade (or the wrong way's Combo) was applied.
    /// </summary>
    private bool LessonAllowsWithdrawal => !_attackUsed;

    /// <summary>The lesson's next timer (the second #9, the wrong way's squads).</summary>
    private TimeSpan? LessonNextDue => _nineAgainDue is { } nine && (_wrongWaveDue is not { } wave || nine < wave) ? nine : _wrongWaveDue;

    /// <summary>The last body of the opening squads fell: the ruler's first lesson.</summary>
    private void LessonOpeningCleared(int sequence)
    {
        if (Lesson != QuestLesson.Opening)
            return;
        Lesson = QuestLesson.FirstLesson;
        var lines = new List<LessonLine>
        {
            // #59 and the objective #50 ride with #1 (one moment, #59 without a place of its own in the queue).
            new(1, Before: (seq, packets) =>
            {
                packets.Add(QuestBattleCodec.BuildLesson(seq, RulerOpeningLine, _battle));
                LessonSent.Add(RulerOpeningLine);
                packets.Add(QuestBattleCodec.BuildLesson(seq, AttackObjective, _battle));
                LessonSent.Add(AttackObjective);
            }, Delay: FirstLessonDelay),
        };
        for (ushort text = 2; text < FirstLessonLast; text++)
            lines.Add(new(text));
        lines.Add(new(FirstLessonLast, After: (at, _, _) => _officersDue = at + OfficersAfterLesson));
        lines.Add(new(AttackBanner, After: (at, _, _) => _nineAgainDue ??= at + NineAgainWait));
        Chain("the first lesson", sequence, [.. lines]);
    }

    /// <summary>The officers' formations took the field: the lesson waits for an Attack Upgrade.</summary>
    private void LessonOfficersCame()
    {
        if (Lesson == QuestLesson.FirstLesson)
            Lesson = QuestLesson.AttackAwait;
    }

    /// <summary>An applied Flask Upgrade of <paramref name="type"/> (<see cref="TryFlaskUpgrade"/>): the lesson's step for it.</summary>
    private void LessonAfterUpgrade(byte type, int sequence)
    {
        if (Lesson is QuestLesson.FirstLesson or QuestLesson.AttackAwait)
        {
            if (type == (byte)TemperStat.Attack)
            {
                AttackApplied("the Attack Upgrade");
                Chain("the Attack lesson", sequence,
                [
                    // The objective #51 a few seconds after #69 was shown.
                    new(AttackDoneBanner, After: (at, seq, _) => Text(at + ComboObjectiveDelay, QuestBattleCodec.BuildLesson(seq, ComboObjective, _battle), paced: false)),
                    new(10), new(24), new(11), new(12),
                    new(13, After: (at, seq, packets) => ReleaseTroops(seq, packets, at, "the Attack lesson's #13")), new(14), new(15), new(16),
                ]);
                return;
            }
            if (type == FlaskRingMirror.ComboUpgrade)
            {
                AttackApplied("the Combo Upgrade of the wrong way");
                _wrongWay = true;
                Chain("the wrong way's Combo lesson", sequence,
                [
                    new(42), new(ComboDoneBanner), new(17), new(18), new(19), new(20, After: (at, _, _) => _wrongWaveDue = at + WrongWaveAfter), new(21),
                    new(22),
                ]);
                return;
            }
            if (ScoldingOf(type) is { } scold && !_scoldWaiting)
            {
                _scoldWaiting = true;
                Chain($"the scolding for type {type}", sequence, [new(scold, After: (_, _, _) => _scoldWaiting = false)]);
            }
            return;
        }
        if (type != FlaskRingMirror.ComboUpgrade || Lesson is not QuestLesson.ComboAwait)
            return;
        if (_comboLevel >= UpgradeLevelCap)
        {
            Lesson = QuestLesson.LevelThree;
            Chain("the Level 3 lesson", sequence,
            [
                new(LevelThreeBanner, Before: (seq, packets) => { packets.Add(QuestBattleCodec.BuildLesson(seq, StartObjective, _battle)); LessonSent.Add(StartObjective); }),
                new(25), new(26, After: (at, _, _) => _commanderDue = at + CommanderAfterLine), new(27),
                new(QuestBattleCodec.CommanderLine, Before: (seq, packets) =>
                {
                    packets.Add(QuestBattleCodec.BuildClearObjective(seq));
                    packets.Add(QuestBattleCodec.BuildLesson(seq, CommanderObjective, _battle));
                    LessonSent.Add(CommanderObjective);
                }, After: (_, _, _) => Lesson = QuestLesson.Hundreds),
                new(CommanderSeen), new(CommanderGoalText),
            ]);
            return;
        }
        if (_comboLevel == 1 && !_wrongWay && !_comboLessonGiven)
        {
            _comboLessonGiven = true;
            Chain("the Combo lesson", sequence,
            [
                new(23), new(17), new(18), new(19), new(20), new(21),
                new(22, Before: (seq, packets) => { packets.Add(QuestBattleCodec.BuildLesson(seq, LevelObjective, _battle)); LessonSent.Add(LevelObjective); }),
                new(37), new(38), new(39),
            ]);
        }
    }

    private void AttackApplied(string what)
    {
        Lesson = QuestLesson.ComboAwait;
        _attackUsed = true;
        _withdrawDue = null;
        _nineAgainDue = null;
        LessonTrace($"lesson: {what} applied: the officers' withdrawal and the second #9 called off.");
    }

    /// <summary>The ruler's scolding for an applied type while the lesson waits for the Attack Upgrade; null for none.</summary>
    internal static ushort? ScoldingOf(byte type) => type switch
    {
        (byte)TemperStat.Defense => 41,
        FlaskRingMirror.ComboUpgrade => 42,
        (byte)TemperStat.Damage => 43,
        (byte)TemperStat.Life => 44,
        FlaskRingMirror.LevelledUpgrade => 45,
        (byte)TemperStat.Musou => 46,
        _ => null,
    };

    /// <summary>The lesson's timers and its next chain (from <see cref="Poll"/>, before the phases).</summary>
    private void LessonPoll(int sequence, TimeSpan now, List<byte[]> packets)
    {
        _lessonSequence = sequence;
        if (Ending != QuestEnding.None)
            return;
        if (Due(ref _nineAgainDue, now) && Lesson == QuestLesson.AttackAwait)
            Chain("the second #9", sequence, [new(AttackBanner)]);
        if (Due(ref _wrongWaveDue, now))
        {
            Text(now, QuestBattleCodec.BuildLesson(sequence, LevelObjective, _battle), paced: false);
            ReleaseTroops(sequence, packets, now, "the wrong way's #20");
        }
    }

    /// <summary>Starts <paramref name="lines"/> now when no lesson line waits in the queue, else after the chains before it.</summary>
    private void Chain(string name, int sequence, LessonLine[] lines)
    {
        if (Ending != QuestEnding.None)
            return;
        _lessonSequence = sequence;
        if (_lessonPending > 0)
        {
            if (_lessonChains.Count >= LessonChainsWaiting)
            {
                LessonTrace($"lesson: {name} dropped ({_lessonChains.Count} chains wait).");
                return;
            }
            _lessonChains.Enqueue((name, lines));
            return;
        }
        StartChain(name, lines);
    }

    private void StartChain(string name, LessonLine[] lines)
    {
        var now = Elapsed;
        foreach (var line in lines)
        {
            var packet = QuestBattleCodec.BuildLesson(_lessonSequence, line.Text, _battle);
            _lessonLines[packet] = line;
            _lessonPending++;
            Text(now + line.Delay, packet, paced: !QuestBattleCodec.IsObjective(line.Text));
        }
        LessonTrace($"lesson: {name} ({string.Join(", ", lines.Select(line => "#" + line.Text))}) at {now.TotalSeconds:0.0} s.");
    }

    /// <summary>Right before a queued text goes (<see cref="DrainTexts"/>): its speaker and its riders.</summary>
    private void LessonBeforeSent(byte[] packet, List<byte[]> packets)
    {
        if (!_lessonLines.TryGetValue(packet, out var line))
            return;
        if (IsItems)
        {
            if (IsItemsInstructorLine(line.Text))
                RulerSpeaks(_lessonSequence, packets);
            line.Before?.Invoke(_lessonSequence, packets);
            return;
        }
        if (IsBases)
        {
            if (IsBasesRulerLine(line.Text))
                RulerSpeaks(_lessonSequence, packets);
            line.Before?.Invoke(_lessonSequence, packets);
            return;
        }
        // The speaker first: the ruler for his lines (and #59 that rides with #1), the commander for #29.
        if (QuestBattleCodec.IsRulerLine(line.Text) || line.Text == 1)
            RulerSpeaks(_lessonSequence, packets);
        if (line.Text == QuestBattleCodec.CommanderLine)
            CommanderSpeaks(_lessonSequence, packets);
        line.Before?.Invoke(_lessonSequence, packets);
    }

    /// <summary>A line of the end (#33, #36, #48, #49, #40) in the queue: its speaker comes with it as with the lesson's.</summary>
    private void ClosingText(TimeSpan due, ushort text, int sequence)
    {
        var packet = QuestBattleCodec.BuildLesson(sequence, text, _battle);
        _lessonLines[packet] = new LessonLine(text, Counted: false);
        Text(due, packet, paced: true);
    }

    /// <summary>Right after a queued text went at <paramref name="at"/>: the line's consequence and the next chain.</summary>
    private void LessonAfterSent(byte[] packet, TimeSpan at, List<byte[]> packets)
    {
        if (!_lessonLines.Remove(packet, out var line))
            return;
        LessonSent.Add(line.Text);
        line.After?.Invoke(at, _lessonSequence, packets);
        if (line.Counted && --_lessonPending == 0 && _lessonChains.TryDequeue(out var next))
            StartChain(next.Name, next.Lines);
    }

    /// <summary>The end began: the lesson's unsent lines and chains are dropped (the closing lines follow).</summary>
    private void LessonEnded()
    {
        foreach (var packet in _lessonLines.Keys)
            _texts.RemoveAll(text => ReferenceEquals(text.Packet, packet));
        _lessonLines.Clear();
        _lessonChains.Clear();
        _lessonPending = 0;
        _nineAgainDue = _wrongWaveDue = null;
    }

    /// <summary>The ruler takes the field at his CAPF place before his first line (event 29, no members, role 127, never hit).</summary>
    private void RulerSpeaks(int sequence, List<byte[]> packets)
    {
        if (_rulerOut)
            return;
        _rulerOut = true;
        // 545: CAPF 712's object 2 at (225, 5) (QuestBasesCapf.cs).
        var ruler = IsBases ? QuestBasesCapf.Ruler : IsItems ? QuestItemsCapf.Instructor : QuestBattleCapf.Ruler;
        packets.Add(TutorialNpcGroupCodec.Build(sequence, ruler.Spawn, [], RulerRole, TutorialStageCodec.InitialHealth,
            TutorialStageCodec.InitialHealth));
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        LessonTrace($"lesson: the ruler (object {ruler.Object}) takes the field at ({ruler.X}, {ruler.Z}) " +
            $"with role {RulerRole} before his first line.");
    }

    /// <summary>The commander's #29 only after his event 32: he takes the field now when his time has not come yet.</summary>
    private void CommanderSpeaks(int sequence, List<byte[]> packets)
    {
        if (_commanderOut)
            return;
        _commanderDue = null;
        FieldCommander(sequence, packets, Elapsed);
    }

    private void LessonTrace(string text)
    {
        if (_lessonLines_ >= 60)
            return;
        _lessonLines_++;
        ConsoleLog.Info($"{_retailTag} quest {_battle.Task} {text}");
    }
}
