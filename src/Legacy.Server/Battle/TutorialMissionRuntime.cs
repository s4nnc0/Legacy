using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

internal sealed partial class TutorialMissionRuntime
{
    internal const byte RulerRole = 126;
    /// <summary>Authored actor of the instructor; the cue default speaker.</summary>
    private const ushort InstructorActor = 11;
    internal const byte InstructorRole = 127;
    private static readonly TimeSpan LineDelay = TimeSpan.FromSeconds(3);
    /// <summary>Leaders per reinforcement wave: the 21 objects left after the opening, in three waves.</summary>
    private const int ReinforcementWaveSize = 7;
    /// <summary>Pacing inside a lesson hand-over.</summary>
    private static readonly TimeSpan PromptDelay = TimeSpan.FromSeconds(1.25);
    /// <summary>Quiet time before the instructor repeats the key of a lesson he is still waiting for.</summary>
    private static readonly TimeSpan LessonReminderDelay = TimeSpan.FromSeconds(20);
    private readonly TutorialMissionProgress _progress;
    private readonly BronzeSpearLessonRecognizer _recognizer;
    private readonly TimeProvider _clock;
    private readonly ushort[] _health = new ushort[128];
    private readonly bool[] _activeEnemies = new bool[128];
    private readonly bool[] _everSpawned = new bool[128];
    private readonly TutorialEnemyIdentity?[] _enemyIdentities = new TutorialEnemyIdentity?[128];
    private readonly Dictionary<ushort, byte> _objectRoles = [];
    private readonly Queue<Cue> _cues = new();
    private ulong _ordinal;
    private long _scheduleStarted;
    private TimeSpan _scheduleOffset;
    private bool _approachReady;
    private bool _begun;
    private TimeSpan? _lessonReminderDue;

    private enum CueKind { Notification, Speech, Objective, ClearObjective, ApproachReady, ArmLesson, SpawnWave }
    private readonly record struct Cue(TimeSpan Due, CueKind Kind, ushort Text = 0, ushort Actor = 11,
        ushort? ReferencedActor = null);

    public TutorialMissionRuntime(string clientSha256, WeaponInstance weapon, TimeProvider clock)
    {
        _clock = clock;
        _recognizer = new BronzeSpearLessonRecognizer(clientSha256, weapon);
        if (!_recognizer.IsSupportedProfile)
            throw new InvalidDataException("The first battle's lessons need an accepted client and an unlocked Bronze Spear with default emblems.");
        // Opening templates contain five members.
        var records = TutorialStageCodec.Hostiles;
        for (var index = 0; index < records.Count; index++)
            _objectRoles.Add(records[index].ObjectId, checked((byte)(index + 1)));
        _objectRoles.Add(TutorialStageCodec.CaptainObjectId, TutorialStageCodec.CaptainRole);
        var opening = new TutorialWaveDefinition(records.Take(TutorialOpeningSquads.ObjectCount)
            .SelectMany(TutorialOpeningSquads.Expand).ToArray());
        // The authored objects the opening does not use come back as single leaders, three even waves.
        var reinforcements = records.Skip(TutorialOpeningSquads.ObjectCount).Chunk(ReinforcementWaveSize).Select(chunk =>
            new TutorialWaveDefinition(chunk.Select(spawn =>
                new TutorialEnemyIdentity(spawn.ObjectId, 0)).ToArray())).ToArray();
        // The authored captain closes the attempt alone, as its own final wave.
        var captain = new TutorialWaveDefinition([new TutorialEnemyIdentity(TutorialStageCodec.CaptainObjectId, 0)]);
        // testing.progression retail: the retail waves, 245 bodies (TutorialRetailWaves, TutorialMissionRuntime.RetailWaves.cs).
        if (_retailWaves) _progress = new TutorialMissionProgress(TutorialRetailWaves.Definition(), clock); else
        _progress = new TutorialMissionProgress(
            new TutorialMissionDefinition([opening], reinforcements, captain), clock);
        _health[0] = _health[RulerRole] = _health[InstructorRole] = TutorialStageCodec.InitialHealth;
    }

    public TutorialMissionPhase Phase => _progress.Phase;
    public int Revision => _progress.Revision;
    public int WaveEpoch => _progress.WaveEpoch;
    public ushort KnockoutCount => _progress.PlayerKnockoutCount;
    public bool IsVictory => Phase == TutorialMissionPhase.Complete;
    public bool HasTimedOut => Phase == TutorialMissionPhase.TimedOut;
    public TimeSpan? FinishedElapsed => _progress.FinishedElapsed;
    public TimeSpan? RemainingTime => _progress.RemainingTime;
    // testing.progression retail: after the end the closing lines and the pause after them are scheduled
    // (TutorialMissionRuntime.RetailGrade.cs).
    public TimeSpan? NextCueDelay => Legacy.Server.Configuration.ProgressionRules.Retail ? RetailItemsSooner(CueDelay) : CueDelay;
    private TimeSpan? CueDelay => _retailWaves && _retailFellAt is not null ? RetailNextWithRevive : Legacy.Server.Configuration.ProgressionRules.Retail && _retailEnding is not null ? RetailNextDelay : !_begun || _progress.IsTerminal || _cues.Count == 0
        ? null : MaxZero(_cues.Peek().Due - _clock.GetElapsedTime(_scheduleStarted));
    internal IReadOnlyList<byte> ActiveEnemyRoles => Enumerable.Range(1, 125)
        .Where(role => _activeEnemies[role] && _health[role] > 0).Select(role => (byte)role).ToArray();

    public IReadOnlyList<byte[]> BuildStartup(int sequence)
    {
        // Native state7 starts the map camera path BEFORE sending02:08.
        return TutorialStageCodec.BuildOpeningHandshake();
    }

    public IReadOnlyList<byte[]> BuildPlayerReady(int sequence)
    {
        var packets = TutorialStageCodec.BuildActorSetup(sequence, includeHostiles: false).ToList();
        // Bind the player and authored allies before simulation or dialogue.
        packets.InsertRange(packets.Count - 1,
        [
            TutorialNpcGroupCodec.Build(sequence, new(2, 10, 125, 125, 0), [], RulerRole, 1600, 1600),
            TutorialNpcGroupCodec.Build(sequence, new(11, 18, 115, 175, 0), [], InstructorRole, 1600, 1600)
        ]);
        return packets;
    }

    public void Begin()
    {
        if (!_progress.Begin()) return;
        _begun = true;
        ResetSchedule();
        // testing.progression retail: the start as retail, #2, #90, #4 (TutorialMissionRuntime.RetailWaves.cs).
        if (_retailWaves) { ScheduleRetailStart(); return; }
        Add(CueKind.Notification, 1);
        Add(CueKind.Objective, 58);
        Add(CueKind.Speech, 2, 2, pause: true, referencedActor: 3);
        Add(CueKind.Speech, 3, pause: true, referencedActor: 2);
        Add(CueKind.Speech, 4, pause: true);
        Add(CueKind.ApproachReady);
    }

    // Batch revision is captured once before processing the entire decoded packet.
    public void ObserveAction(int batchRevision, ClientActionEvent action)
    {
        if (!_begun || _progress.IsTerminal || action.Role != 0) return;
        if (_ordinal == ulong.MaxValue) throw new InvalidOperationException("Tutorial observation ordinal exhausted.");
        var recognized = _recognizer.Observe(batchRevision, ++_ordinal, action, out var lesson);
        // testing.progression retail: at 8:00 the queued lines finish and the closing lines of the end by time follow them.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) { if (_progress.TryExpire()) { BeginRetailTimeUp(); return; } } else
        if (_progress.TryExpire()) { _cues.Clear(); _recognizer.Disarm(); return; }
        if (Phase == TutorialMissionPhase.ApproachRuler && _approachReady)
        {
            var dx = (long)action.X - 6250;
            var dz = (long)action.Z - 6250;
            if (dx * dx + dz * dz <= 600L * 600 && _progress.ReachedRuler(batchRevision))
            {
                // testing.progression retail: at the ruler #7, #65, then group I with #8 (TutorialMissionRuntime.RetailWaves.cs).
                if (_retailWaves) { ScheduleRetailArrival(); return; }
                ResetSchedule();
                Add(CueKind.ClearObjective);
                Add(CueKind.Speech, 7, pause: true);
                Add(CueKind.Objective, 64);
                Add(CueKind.SpawnWave);
            }
        }
        else if (recognized && _progress.DemonstratedLesson(batchRevision, lesson))
        {
            ScheduleNextLesson(lesson);
        }
    }

    public bool TryHit(byte attacker, byte target, out TutorialDamageResult result)
    {
        result = default;
        if (!_begun || _progress.IsTerminal || !_progress.TryAcceptObservation(out var acceptedElapsed) ||
            attacker >= 128 || target >= 128 || _health[attacker] == 0 || _health[target] == 0)
            return false;
        var friendlyAttacker = IsFriendly(attacker);
        var enemyAttacker = _activeEnemies[attacker];
        if (!(friendlyAttacker && _activeEnemies[target]) && !(enemyAttacker && IsFriendly(target)))
            return false;
        var remaining = Math.Max(IsFriendly(target) ? 1 : 0,
            _health[target] - (attacker == 0 ? 400 : 120));
        // testing.progression retail: under the retail waves an enemy's hit takes the player down to 0
        // (TutorialMissionRuntime.RetailFall.cs).
        if (_retailWaves && target == TutorialStageCodec.PlayerRole) remaining = Math.Max(0, _health[target] - 120);
        // testing.progression retail: the hit by the NPC stats formula, 400 / 120 where none applies
        // (TutorialMissionRuntime.RetailDamage.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) remaining = RetailRemaining(attacker, target, remaining);
        _health[target] = checked((ushort)remaining);
        // testing.progression retail: the player falls and comes back later, the attempt goes on (TutorialMissionRuntime.RetailFall.cs).
        if (_retailWaves && target == TutorialStageCodec.PlayerRole && remaining == 0) { RetailPlayerFalls(); result = new(0, false, KnockoutCount, IsVictory); return true; }
        var defeated = remaining == 0;
        if (defeated)
        {
            _activeEnemies[target] = false;
            var enemy = _enemyIdentities[target] ??
                throw new InvalidOperationException("An active tutorial role has no authored member identity.");
            var oldPhase = Phase;
            var oldEpoch = WaveEpoch;
            if (!_progress.EnemyDefeatedAt(oldEpoch, enemy, attacker == 0, acceptedElapsed))
            {
                if (HasTimedOut) return false;
                throw new InvalidOperationException("An active enemy was not owned by the current tutorial wave.");
            }
            // testing.progression retail: the fallen role, and the captain's fall ends his phase (TutorialMissionRuntime.RetailWaves.cs).
            if (_retailWaves) RetailAfterDefeat(target, enemy, oldPhase, acceptedElapsed);
            // testing.progression retail: Hua Tuo's Journal, a named enemy felled by the player (TutorialMissionRuntime.ItemEffects.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) RetailItemsAfterDefeat(attacker, target, enemy);
            // testing.progression retail: the closing lines of the end go before the grade and 64:02 (TutorialRetailGrade).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && IsVictory) BeginRetailEnding(oldPhase == TutorialMissionPhase.Captain ? TutorialRetailEnding.CaptainDefeated : TutorialRetailEnding.WavesCleared); else
            // testing.progression retail: the next step of the retail waves (TutorialMissionRuntime.RetailWaves.cs).
            if (_retailWaves) RetailPhaseChange(oldPhase, oldEpoch, enemy); else
            if (IsVictory)
            {
                ResetSchedule();
                // Send concluding text before the existing native terminal exchange; no extra combat time can undo the frozen success.
                Add(CueKind.ClearObjective);
                if (oldPhase == TutorialMissionPhase.Captain)
                {
                    Add(CueKind.Notification, 98, pause: true); // The captain is down
                    Add(CueKind.Notification, 97, pause: true); // The ruler is back
                }
                Add(CueKind.Notification, 47);
                Add(CueKind.Speech, 50, 2);
            }
            else if (Phase == TutorialMissionPhase.Captain && oldPhase != Phase)
            {
                // The soldier waves are cleared: the captain alone is left, at the middle of the field, with his own objective line.
                ResetSchedule();
                Add(CueKind.ClearObjective);
                Add(CueKind.Speech, 74, pause: true); // Charge attacks work on tougher enemies
                Add(CueKind.Notification, 79);
                Add(CueKind.Objective, _progress.ObjectiveText!.Value);
                Add(CueKind.SpawnWave);
            }
            else if (oldPhase != Phase)
            {
                ResetSchedule();
                // Armed before the instructor speaks.
                Add(CueKind.ArmLesson);
                Add(CueKind.ClearObjective);
                Add(CueKind.Notification, 15);
                Add(CueKind.Speech, 17, pause: true);
                Add(CueKind.Speech, 18, pause: true);
                ScheduleLessonPrompt();
            }
            else if (oldEpoch != WaveEpoch)
            {
                ResetSchedule();
                Add(CueKind.Notification, 96, pause: true);
                Add(CueKind.SpawnWave);
                if (WaveEpoch == 3)
                {
                    Add(CueKind.Speech, 99, pause: true);
                    Add(CueKind.Speech, 100, pause: true);
                    Add(CueKind.Speech, 101, pause: true);
                }
            }
        }
        result = new(checked((ushort)remaining), defeated, KnockoutCount, IsVictory);
        return true;
    }

    public IReadOnlyList<byte[]> Poll(int sequence)
    {
        var packets = new List<byte[]>();
        if (!_begun) return packets;
        // testing.progression retail: the player's fall (event 7 for role 0) and its recovery (event 28)
        // (TutorialMissionRuntime.RetailFall.cs).
        if (_retailWaves) RetailFallPoll(sequence, packets);
        // testing.progression retail: the special item's Life and Musou (TutorialMissionRuntime.ItemEffects.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) RetailItemsPoll(sequence, packets);
        // testing.progression retail: at 8:00 the queued lines finish and the closing lines of the end by time follow them.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) { if (_progress.TryExpire() || HasTimedOut) BeginRetailTimeUp(); } else
        if (_progress.TryExpire() || HasTimedOut)
        {
            _recognizer.Disarm();
            _cues.Clear();
            return packets;
        }
        while (_cues.Count > 0 && _cues.Peek().Due <= _clock.GetElapsedTime(_scheduleStarted))
        {
            var cue = _cues.Dequeue();
            if (Legacy.Server.Configuration.ProgressionRules.Retail && cue is { Kind: CueKind.Notification, Text: MusouLessonText }) _musouLessonSent = true;
            switch (cue.Kind)
            {
                // testing.progression retail: a closing line that names an authored actor is event 22 command 72 (TutorialRetailGrade).
                case CueKind.Notification when Legacy.Server.Configuration.ProgressionRules.Retail && cue.ReferencedActor is { } namedActor:
                    packets.Add(TutorialRetailGrade.BuildReferencedNotification(sequence, cue.Text, namedActor)); break;
                case CueKind.Notification: packets.Add(TutorialMissionPresentationCodec.BuildNotification(sequence, cue.Text)); break;
                case CueKind.Speech:
                    packets.Add(cue.ReferencedActor is { } referencedActor
                        ? TutorialMissionPresentationCodec.BuildReferencedSpeech(sequence, cue.Text, cue.Actor, referencedActor)
                        : TutorialMissionPresentationCodec.BuildSpeech(sequence, cue.Text, cue.Actor));
                    break;
                case CueKind.Objective: packets.Add(TutorialMissionPresentationCodec.BuildObjective(sequence, cue.Text)); break;
                case CueKind.ClearObjective: packets.Add(TutorialMissionPresentationCodec.BuildClearObjective(sequence)); break;
                case CueKind.ApproachReady: _approachReady = true; break;
                case CueKind.ArmLesson:
                    if (_progress.CurrentLesson is { } lesson && !_recognizer.Arm(Revision, lesson, _ordinal))
                        throw new InvalidOperationException("Tutorial lesson prompt could not arm at its drained observation boundary.");
                    break;
                // testing.progression retail: a retail cue's action (TutorialRetailAction, TutorialMissionRuntime.RetailWaves.cs).
                case CueKind.SpawnWave when _retailWaves: RetailAction(sequence, packets, cue.Text); break;
                case CueKind.SpawnWave: SpawnWave(sequence, packets); break;
            }
        }
        AddLessonReminder(sequence, packets);
        // testing.progression retail: the texts sent go onto the model of the client's text queue (TutorialMissionRuntime.RetailGrade.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) NoteClientTexts(packets);
        return packets;
    }

    /// <summary>The instructor repeats a lesson the player has not performed yet.</summary>
    private void AddLessonReminder(int sequence, List<byte[]> packets)
    {
        if (_cues.Count != 0 || _lessonReminderDue is not { } due || _progress.CurrentLesson is not { } pending ||
            _clock.GetElapsedTime(_scheduleStarted) < due)
            return;
        packets.Add(TutorialMissionPresentationCodec.BuildSpeech(sequence, LessonInput(pending), InstructorActor));
        _lessonReminderDue = due + LessonReminderDelay;
    }

    /// <summary>The key line of a lesson: J, K, JK, JJK, JJJK.</summary>
    private static ushort LessonInput(TutorialLesson lesson) => lesson switch
    {
        TutorialLesson.NormalAttack => 20,
        TutorialLesson.Charge1 => 24,
        TutorialLesson.Charge2 => 29,
        TutorialLesson.Charge3 => 32,
        TutorialLesson.Charge4 => 35,
        _ => throw new InvalidOperationException("No tutorial lesson is active.")
    };

    private void SpawnWave(int sequence, List<byte[]> packets)
    {
        if (_progress.CurrentWave is not { } wave) return;
        if (_activeEnemies.Any(active => active)) throw new InvalidOperationException("Tutorial waves overlap.");
        foreach (var group in wave.Enemies.GroupBy(enemy => enemy.AuthoredObject))
        {
            var leader = _objectRoles[group.Key];
            var subordinates = new List<byte>();
            var combinedHealth = 0;
            foreach (var enemy in group)
            {
                var role = TutorialOpeningSquads.Role(leader, enemy.Member);
                if (_everSpawned[role]) throw new InvalidOperationException("The first battle must never reuse an enemy role.");
                _everSpawned[role] = true;
                _enemyIdentities[role] = enemy;
                _health[role] = enemy.Member == 0
                    ? TutorialStageCodec.InitialHealth
                    : TutorialOpeningSquads.SubordinateLogicalHealth;
                _activeEnemies[role] = true;
                combinedHealth += TutorialOpeningSquads.ToWire(role, _health[role]);
                if (enemy.Member != 0) subordinates.Add(role);
            }
            packets.Add(TutorialNpcGroupCodec.Build(sequence, TutorialStageCodec.SpawnForRole(leader),
                subordinates.ToArray(), leader, _health[leader], checked((ushort)combinedHealth)));
        }
        // The bodies are on the field but inert until the simulation bit is raised on them.
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    private void ScheduleNextLesson(TutorialLesson completed)
    {
        ResetSchedule();
        Add(CueKind.ClearObjective);
        Add(CueKind.Notification, checked((ushort)(91 + (int)completed)), pause: true, pauseFor: PromptDelay);
        ushort successText = completed switch
        {
            TutorialLesson.NormalAttack => 21, TutorialLesson.Charge1 => 25,
            TutorialLesson.Charge2 => 30, TutorialLesson.Charge3 => 33,
            TutorialLesson.Charge4 => 36, _ => throw new InvalidOperationException()
        };
        Add(CueKind.Speech, successText, pause: true, pauseFor: PromptDelay);
        if (completed != TutorialLesson.Charge4)
            ArmNextLessonFirst();
        // testing.progression retail: the hand-over to the first wave as retail (TutorialMissionRuntime.RetailWaves.cs).
        if (completed == TutorialLesson.Charge4 && _retailWaves) ScheduleRetailHandOver(); else
        if (completed == TutorialLesson.Charge4)
        {
            Add(CueKind.Speech, 37, pause: true);
            Add(CueKind.Notification, 96, pause: true);
            Add(CueKind.Speech, 39, pause: true);
            Add(CueKind.Speech, 40, pause: true);
            Add(CueKind.Speech, 41, pause: true);
            Add(CueKind.Notification, 42);
            Add(CueKind.Objective, 64);
            Add(CueKind.SpawnWave);
        }
        else ScheduleLessonPrompt();
    }

    private void ArmNextLessonFirst()
    {
        var pending = _cues.ToArray();
        _cues.Clear();
        _cues.Enqueue(new(TimeSpan.Zero, CueKind.ArmLesson));
        foreach (var cue in pending)
            _cues.Enqueue(cue);
    }

    private void ScheduleLessonPrompt()
    {
        var lesson = _progress.CurrentLesson ?? throw new InvalidOperationException("No tutorial lesson is active.");
        var intro = lesson switch
        {
            TutorialLesson.NormalAttack => (ushort)19, TutorialLesson.Charge1 => (ushort)23,
            TutorialLesson.Charge2 => (ushort)26, TutorialLesson.Charge3 => (ushort)31,
            TutorialLesson.Charge4 => (ushort)34,
            _ => throw new InvalidOperationException("No tutorial lesson is active.")
        };
        var input = LessonInput(lesson);
        // testing.progression retail: the intro, "Perform..." and the key line only when the player is late
        // (TutorialMissionRuntime.RetailWaves.cs).
        if (_retailWaves) { ScheduleRetailLessonPrompt(lesson, intro); return; }
        Add(CueKind.Speech, intro, pause: true, pauseFor: PromptDelay);
        Add(CueKind.Speech, input);
        Add(CueKind.Objective, _progress.ObjectiveText!.Value);
        // Arming happened before these lines; the reminder still counts from the spoken request.
        _lessonReminderDue = _scheduleOffset + LessonReminderDelay;
    }

    private void ResetSchedule()
    {
        _cues.Clear();
        _lessonReminderDue = null;
        _scheduleStarted = _clock.GetTimestamp();
        _scheduleOffset = TimeSpan.Zero;
        // testing.progression retail: a block of lines starts once the client has taken the texts it still holds
        // (TutorialMissionRuntime.RetailGrade.cs).
        if (_retailWaves) _scheduleOffset = ClientTextWait;
    }

    private void Add(CueKind kind, ushort text = 0, ushort actor = 11, bool pause = false,
        ushort? referencedActor = null, TimeSpan? pauseFor = null)
    {
        if (_cues.Count >= 16) throw new InvalidOperationException("Tutorial cue bound exceeded.");
        _cues.Enqueue(new(_scheduleOffset, kind, text, actor, referencedActor));
        // testing.progression retail: every text of the battle at the client's pace (TutorialRetailGrade.ClientTextTime).
        if (pause && _retailWaves) _scheduleOffset += TutorialRetailGrade.ClientTextTime; else
        if (pause) _scheduleOffset += pauseFor ?? LineDelay;
    }

    private static bool IsFriendly(byte role) => role is 0 or RulerRole or InstructorRole;
    private static TimeSpan MaxZero(TimeSpan delay) => delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
}
