namespace Legacy.Server.Battle;

/// <summary>
/// The end of the First Battle under <see cref="Configuration.ProgressionTestingRule.Retail"/> (<see cref="TutorialRetailGrade"/>).
/// </summary>
internal sealed partial class TutorialMissionRuntime
{
    /// <summary>The most queued lines kept at 8:00, so the two closing lines fit the cue bound of sixteen.</summary>
    private const int RetailKeptLines = 14;

    private TutorialRetailEnding? _retailEnding;
    private TimeSpan _retailHoldUntil;

    /// <summary>The clock's timestamp of the first text the client got; null before it.</summary>
    private long? _clientTextStart;

    /// <summary>When the client is free to take the next text, by the model, since <see cref="_clientTextStart"/>.</summary>
    private TimeSpan _clientTextFree;

    /// <summary>How the attempt ended under retail; null while it runs, and always under off.</summary>
    internal TutorialRetailEnding? RetailEnding => _retailEnding;

    /// <summary>The grade of the end (<see cref="TutorialRetailGrade.EvaluationOf"/>); null while the attempt runs.</summary>
    internal byte? RetailEvaluation => _retailEnding is { } ending ? TutorialRetailGrade.EvaluationOf(ending) : null;

    /// <summary>Whether the closing lines, or the pause after the last of them, still run.</summary>
    internal bool RetailClosing => _retailEnding is not null &&
        (_cues.Count > 0 || _clock.GetElapsedTime(_scheduleStarted) < _retailHoldUntil);

    /// <summary>The delay to the next closing line, or to the end of the pause after the last; null once both are over.</summary>
    private TimeSpan? RetailNextDelay => !RetailClosing ? null :
        MaxZero((_cues.Count > 0 ? _cues.Peek().Due : _retailHoldUntil) - _clock.GetElapsedTime(_scheduleStarted));

    /// <summary>How long the client still needs before it can take the next text, by the model; zero when it is free.</summary>
    private TimeSpan ClientTextWait => _clientTextStart is { } start
        ? MaxZero(_clientTextFree - _clock.GetElapsedTime(start)) : TimeSpan.Zero;

    /// <summary>The end by a kill: the queue is replaced by the closing lines of <paramref name="ending"/>.</summary>
    private void BeginRetailEnding(TutorialRetailEnding ending)
    {
        if (_retailEnding is not null || ending == TutorialRetailEnding.TimeUp)
            return;
        _retailEnding = ending;
        _recognizer.Disarm();
        ResetSchedule();
        if (ending == TutorialRetailEnding.CaptainDefeated && _retailWaves)
            ScheduleRetailCaptainFallen();
        if (ending == TutorialRetailEnding.WavesCleared)
            _scheduleOffset = LineDelay;
        if (ClientTextWait > _scheduleOffset)
            _scheduleOffset = ClientTextWait;
        AddRetailClosingLines(ending);
    }

    /// <summary>
    /// The end by time: the queued lines stay, each at its own time or later, when the client is free for it; everything else in the queue
    /// goes; the closing lines follow them.
    /// </summary>
    private void BeginRetailTimeUp()
    {
        if (_retailEnding is not null)
            return;
        _retailEnding = TutorialRetailEnding.TimeUp;
        _recognizer.Disarm();
        _lessonReminderDue = null;
        var kept = _cues.Where(cue => cue.Kind is CueKind.Notification or CueKind.Speech).Take(RetailKeptLines).ToArray();
        _cues.Clear();
        var free = _clock.GetElapsedTime(_scheduleStarted) + ClientTextWait;
        foreach (var cue in kept)
        {
            var due = cue.Due > free ? cue.Due : free;
            _cues.Enqueue(cue with { Due = due });
            free = due + TutorialRetailGrade.ClientTextTime;
        }
        _scheduleOffset = free;
        AddRetailClosingLines(TutorialRetailEnding.TimeUp);
    }

    private void AddRetailClosingLines(TutorialRetailEnding ending)
    {
        var last = _scheduleOffset;
        foreach (var line in TutorialRetailGrade.ClosingLines(ending))
        {
            last = _scheduleOffset;
            // The ruler who left the field takes it again before the line that names him (#97) and his own #49 and #50: their record is
            // read when the client takes them.
            if (line.Reference == TutorialRetailGrade.RulerActor && _retailRulerAway)
                Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.RulerReturns);
            Add(line.Speech ? CueKind.Speech : CueKind.Notification, line.Text, line.Speech ? line.Actor : InstructorActor, pause: true,
                referencedActor: line.Reference, pauseFor: TutorialRetailGrade.ClientTextTime);
        }
        _retailHoldUntil = last + TutorialRetailGrade.ClosingHold;
    }

    private void NoteClientTexts(IReadOnlyList<byte[]> packets)
    {
        foreach (var packet in packets)
        {
            if (!TutorialRetailGrade.IsClientText(packet))
                continue;
            _clientTextStart ??= _clock.GetTimestamp();
            var taken = ClientTextWait;
            _clientTextFree = _clock.GetElapsedTime(_clientTextStart.Value) + taken + TutorialRetailGrade.ClientTextTime;
            if (_retailEnding is null)
                continue;
            var hold = _clock.GetElapsedTime(_scheduleStarted) + taken + TutorialRetailGrade.ClosingHold;
            if (hold > _retailHoldUntil)
                _retailHoldUntil = hold;
        }
    }
}
