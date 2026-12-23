namespace Legacy.Server.Battle;

/// <summary>
/// The waves of the First Battle under <see cref="Configuration.ProgressionTestingRule.Retail"/> (<see cref="TutorialRetailWaves"/>), taken
/// once when the attempt is built (an attempt keeps its waves to its end).
/// </summary>
internal sealed partial class TutorialMissionRuntime
{
    private const byte RoleFree = 0, RoleFielded = 1, RoleFallen = 2;

    /// <summary>Whether this attempt runs the retail waves: the rule when the attempt was built.</summary>
    private readonly bool _retailWaves = Legacy.Server.Configuration.ProgressionRules.Retail;

    /// <summary>The server's view of the client's role records of the enemies: free, on the field, fallen (not released).</summary>
    private readonly byte[] _retailRoleState = new byte[128];

    /// <summary>The free enemy roles, the longest free first.</summary>
    private readonly Queue<byte> _retailFreeRoles = new(Enumerable.Range(TutorialRetailWaves.FirstEnemyRole,
        TutorialRetailWaves.LastEnemyRole - TutorialRetailWaves.FirstEnemyRole + 1).Select(role => (byte)role));

    /// <summary>Whether a role holds a member of a group (its Life on the client's member scale) rather than its leader.</summary>
    private readonly bool[] _retailMember = new bool[128];

    /// <summary>The objects that were on the field in this attempt: the next time they come, event 15 re-arms them first.</summary>
    private readonly HashSet<ushort> _retailFielded = [];

    private int _retailOpeningOneLeft = TutorialRetailWaves.OpeningOne.Length * TutorialRetailWaves.Members;
    private bool _retailDeparting, _retailRulerAway, _retailRetreated;

    /// <summary>The enemies' morale on the client: its team reset's until the first command 89 of the attempt.</summary>
    private byte _retailEnemyMorale = TutorialRetailWaves.ResetMorale;

    /// <summary>
    /// Whether this attempt runs the retail waves (the Battle processor sends their Life, fallen roles and K.O.s by them).
    /// </summary>
    internal bool RetailWaves => _retailWaves;

    /// <summary>The enemies' morale the client holds now (<see cref="TutorialRetailWaves.MaximumAt"/>).</summary>
    internal byte RetailEnemyMorale => _retailEnemyMorale;

    /// <summary>Whether the ruler has left the field (his role released) and not returned.</summary>
    internal bool RetailRulerAway => _retailRulerAway;

    /// <summary>The role of a body on the field now; null when it is not on the field.</summary>
    internal byte? RoleOf(ushort authoredObject, byte member)
    {
        for (var role = TutorialRetailWaves.FirstEnemyRole; role <= TutorialRetailWaves.LastEnemyRole; role++)
            if (_activeEnemies[role] && _enemyIdentities[role] is { } identity && identity.AuthoredObject == authoredObject && identity.Member == member)
                return role;
        return null;
    }

    /// <summary>The Life event 37 carries for a role.</summary>
    internal ushort RetailHealthWire(byte role, ushort life)
    {
        if (role == TutorialStageCodec.PlayerRole)
            return TutorialPlayerHealth.ToWire(role, life);
        if (role > TutorialRetailWaves.LastEnemyRole)
            return life;
        var soldier = _enemyIdentities[role] is { } identity && identity.AuthoredObject != TutorialStageCodec.CaptainObjectId;
        if (_retailMember[role])
        {
            if (life > TutorialOpeningSquads.SubordinateLogicalHealth)
                throw new ArgumentOutOfRangeException(nameof(life));
            var member = soldier ? TutorialRetailWaves.MaximumAt(_retailEnemyMorale, TutorialOpeningSquads.SubordinateHealth) : TutorialOpeningSquads.SubordinateHealth;
            return checked((ushort)((life * member + TutorialOpeningSquads.SubordinateLogicalHealth - 1) / TutorialOpeningSquads.SubordinateLogicalHealth));
        }
        if (!soldier)
            return life;
        if (life > TutorialStageCodec.InitialHealth)
            throw new ArgumentOutOfRangeException(nameof(life));
        var leader = TutorialRetailWaves.MaximumAt(_retailEnemyMorale, TutorialRetailWaves.SoldierLeaderMaximum);
        return checked((ushort)((life * leader + TutorialStageCodec.InitialHealth - 1) / TutorialStageCodec.InitialHealth));
    }

    private void ScheduleRetailStart()
    {
        Add(CueKind.Objective, 58);
        Add(CueKind.Speech, 2, TutorialRetailGrade.RulerActor, pause: true, referencedActor: TutorialStageCodec.PlayerObjectId);
        Add(CueKind.Notification, 90, pause: true, referencedActor: TutorialRetailGrade.RulerActor);
        Add(CueKind.Notification, 4, pause: true);
        Add(CueKind.ApproachReady);
    }

    /// <summary>
    /// At the ruler: #7, the ruler's #65, group I with #8 and the objective, #78, and the ruler's leaving if group I still stands.
    /// </summary>
    private void ScheduleRetailArrival()
    {
        ResetSchedule();
        Add(CueKind.ClearObjective);
        Add(CueKind.Notification, 7, pause: true);
        Add(CueKind.Speech, 65, TutorialRetailGrade.RulerActor, pause: true);
        var came = _scheduleOffset;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.OpeningOne);
        Add(CueKind.Objective, 64);
        Add(CueKind.Notification, 8, pause: true);
        Add(CueKind.Notification, 78, pause: true);
        _scheduleOffset = came + TutorialRetailWaves.RulerWait;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.RulerDeparts);
    }

    private void ScheduleRetailDeparture(bool cleared)
    {
        _retailDeparting = true;
        ResetSchedule();
        if (cleared && _scheduleOffset < TutorialRetailWaves.Turn)
            _scheduleOffset = TutorialRetailWaves.Turn;
        Add(CueKind.Speech, 9, TutorialRetailGrade.RulerActor, pause: true);
        Add(CueKind.Speech, 10, pause: true, referencedActor: TutorialRetailGrade.RulerActor);
        Add(CueKind.Speech, 12, TutorialRetailGrade.RulerActor, pause: true);
        var left = _scheduleOffset;
        Add(CueKind.Notification, 13, pause: true, referencedActor: TutorialRetailGrade.RulerActor);
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.RulerLeavesOpeningTwo);
        Add(CueKind.Notification, 11, pause: true);
        _scheduleOffset = left + TutorialRetailWaves.RetreatWait;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.Retreat);
    }

    /// <summary>
    /// The enemy withdraws: #14, #15, the Instructor's #17, #18 and #1, then the Normal Attack lesson, armed at once (the lines wait for
    /// the client, the lesson does not).
    /// </summary>
    private void ScheduleRetailRetreat()
    {
        _retailRetreated = true;
        ResetSchedule();
        var free = _scheduleOffset;
        _scheduleOffset = TimeSpan.Zero;
        Add(CueKind.ArmLesson);
        Add(CueKind.ClearObjective);
        _scheduleOffset = free;
        Add(CueKind.Notification, 14, pause: true);
        Add(CueKind.Notification, 15, pause: true);
        Add(CueKind.Speech, 17, pause: true);
        Add(CueKind.Speech, 18, pause: true);
        Add(CueKind.Speech, 1, pause: true);
        ScheduleLessonPrompt();
    }

    private void ScheduleRetailLessonPrompt(TutorialLesson lesson, ushort intro)
    {
        Add(CueKind.Speech, intro, pause: true);
        var perform = _scheduleOffset;
        Add(CueKind.Notification, checked((ushort)(TutorialRetailWaves.PerformText + (int)lesson)));
        Add(CueKind.Objective, _progress.ObjectiveText!.Value);
        _scheduleOffset = perform + TutorialRetailWaves.LessonKeyWait;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.LessonKey);
    }

    /// <summary>The key line of the lesson that still waits, as a notification (command 0); nothing once no lesson waits.</summary>
    private void RetailLessonKey(int sequence, List<byte[]> packets)
    {
        if (_progress.CurrentLesson is { } pending)
            packets.Add(TutorialMissionPresentationCodec.BuildNotification(sequence, LessonInput(pending)));
    }

    /// <summary>
    /// After Charge Attack 4 (#95 and #36 are queued): #37, the first wave with #38, #39, #42 with the objective, #41, #43, #44.
    /// </summary>
    private void ScheduleRetailHandOver()
    {
        Add(CueKind.Speech, 37, pause: true);
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.WaveOne);
        Add(CueKind.Notification, 38, pause: true);
        Add(CueKind.Speech, 39, pause: true);
        Add(CueKind.Objective, 64);
        Add(CueKind.Notification, 42, pause: true);
        Add(CueKind.Speech, 41, pause: true);
        Add(CueKind.Speech, 43, pause: true);
        Add(CueKind.Speech, 44, pause: true);
    }

    /// <summary>The first wave is cleared.</summary>
    private void ScheduleRetailWaveTwo()
    {
        ResetSchedule();
        var free = _scheduleOffset;
        _scheduleOffset = TutorialRetailWaves.Turn;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.WaveTwo);
        if (free > _scheduleOffset)
            _scheduleOffset = free;
        var announced = _scheduleOffset;
        Add(CueKind.Notification, 104, pause: true);
        Add(CueKind.Speech, 105, pause: true);
        if (_scheduleOffset < announced + TutorialRetailWaves.MusouLessonWait)
            _scheduleOffset = announced + TutorialRetailWaves.MusouLessonWait;
        Add(CueKind.Speech, 99, pause: true);
        Add(CueKind.Speech, 103, pause: true);
        Add(CueKind.Speech, 100, pause: true);
        Add(CueKind.Notification, 101, pause: true);
    }

    /// <summary>
    /// The second wave is cleared with 190 player K.O.s: the captain's phase after the turn with its objective, #70 and #75.
    /// </summary>
    private void ScheduleRetailCaptain()
    {
        ResetSchedule();
        var free = _scheduleOffset;
        _scheduleOffset = TutorialRetailWaves.Turn;
        Add(CueKind.ClearObjective);
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.Captain);
        Add(CueKind.Objective, _progress.ObjectiveText!.Value);
        if (free > _scheduleOffset)
            _scheduleOffset = free;
        Add(CueKind.Notification, 70, pause: true);
        Add(CueKind.Notification, 75, pause: true);
    }

    /// <summary>After an enemy's accepted fall: its role is fallen (released at the next field).</summary>
    private void RetailAfterDefeat(byte role, TutorialEnemyIdentity enemy, TutorialMissionPhase oldPhase, TimeSpan elapsed)
    {
        if (role is >= TutorialRetailWaves.FirstEnemyRole and <= TutorialRetailWaves.LastEnemyRole)
            _retailRoleState[role] = RoleFallen;
        if (oldPhase != TutorialMissionPhase.Captain || Phase != TutorialMissionPhase.Captain ||
            enemy != new TutorialEnemyIdentity(TutorialStageCodec.CaptainObjectId, 0) || _progress.CurrentWave is not { } wave)
            return;
        foreach (var other in wave.Enemies.ToArray())
            _progress.EnemyDefeatedAt(WaveEpoch, other, creditedToPlayer: false, elapsed);
        for (var other = TutorialRetailWaves.FirstEnemyRole; other <= TutorialRetailWaves.LastEnemyRole; other++)
            _activeEnemies[other] = false;
    }

    /// <summary>The next step after a fall that did not end the attempt.</summary>
    private void RetailPhaseChange(TutorialMissionPhase oldPhase, int oldEpoch, TutorialEnemyIdentity enemy)
    {
        if (IsVictory || HasTimedOut)
            return;
        if (Phase == TutorialMissionPhase.OpeningWaves)
        {
            if (Array.IndexOf(TutorialRetailWaves.OpeningOne, enemy.AuthoredObject) >= 0 && --_retailOpeningOneLeft == 0 && !_retailDeparting)
                ScheduleRetailDeparture(cleared: true);
        }
        else if (oldPhase == TutorialMissionPhase.OpeningWaves && Phase == TutorialMissionPhase.NormalAttack)
        {
            if (!_retailRetreated)
                ScheduleRetailRetreat();
        }
        else if (Phase == TutorialMissionPhase.Reinforcements && oldEpoch != WaveEpoch)
        {
            ScheduleRetailWaveTwo();
        }
        else if (Phase == TutorialMissionPhase.Captain && oldPhase != Phase)
        {
            ScheduleRetailCaptain();
        }
    }

    /// <summary>The action of a retail cue whose time has come.</summary>
    private void RetailAction(int sequence, List<byte[]> packets, ushort code)
    {
        switch ((TutorialRetailAction)code)
        {
            case TutorialRetailAction.OpeningOne: RetailField(sequence, packets, TutorialRetailWaves.OpeningOne); break;
            case TutorialRetailAction.RulerDeparts:
                if (!_retailDeparting && Phase == TutorialMissionPhase.OpeningWaves)
                    ScheduleRetailDeparture(cleared: false);
                break;
            case TutorialRetailAction.RulerLeavesOpeningTwo:
                RetailRulerLeaves(sequence, packets);
                RetailField(sequence, packets, TutorialRetailWaves.OpeningTwo);
                break;
            case TutorialRetailAction.Retreat: RetailRetreat(sequence, packets); break;
            case TutorialRetailAction.WaveOne: RetailField(sequence, packets, TutorialRetailWaves.WaveOne); break;
            case TutorialRetailAction.WaveTwo: RetailField(sequence, packets, TutorialRetailWaves.WaveTwo); break;
            case TutorialRetailAction.Captain: RetailField(sequence, packets, TutorialRetailWaves.CaptainPhase); break;
            case TutorialRetailAction.RulerReturns: RetailRulerReturns(sequence, packets); break;
            case TutorialRetailAction.CaptainFallen: RetailCaptainFallen(sequence, packets); break;
            case TutorialRetailAction.LessonKey: RetailLessonKey(sequence, packets); break;
            default: throw new InvalidOperationException($"Unknown First Battle retail action {code}.");
        }
    }

    /// <summary>Squads take the field.</summary>
    private void RetailField(int sequence, List<byte[]> packets, IReadOnlyList<ushort> objects)
    {
        if (_progress.CurrentWave is not { } wave || _progress.IsTerminal)
            return;
        var morale = ReferenceEquals(objects, TutorialRetailWaves.CaptainPhase) ? TutorialRetailWaves.CaptainMorale : TutorialRetailWaves.OpeningMorale;
        if (morale != _retailEnemyMorale)
        {
            packets.Add(TutorialRetailWaves.BuildMorale(sequence, TutorialRetailWaves.EnemyTeam, morale));
            _retailEnemyMorale = morale;
        }
        for (var role = TutorialRetailWaves.FirstEnemyRole; role <= TutorialRetailWaves.LastEnemyRole; role++)
            if (_retailRoleState[role] == RoleFallen)
                RetailRelease(sequence, packets, role);
        foreach (var item in objects)
            if (!_retailFielded.Add(item))
                packets.Add(TutorialRetailWaves.BuildRearm(sequence, item));
        var members = new byte[TutorialRetailWaves.Members - 1];
        foreach (var item in objects)
        {
            var leader = RetailTake(wave, new TutorialEnemyIdentity(item, 0), member: false);
            var combined = (int)_health[leader];
            for (var member = 1; member < TutorialRetailWaves.Members; member++)
            {
                var role = RetailTake(wave, new TutorialEnemyIdentity(item, checked((byte)member)), member: true);
                members[member - 1] = role;
                combined += RetailHealthWire(role, _health[role]);
            }
            packets.Add(TutorialNpcGroupCodec.Build(sequence, TutorialStageCodec.SpawnForRole(_objectRoles[item]), members, leader,
                _health[leader], checked((ushort)combined)));
        }
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>A free role for a body of the current wave, on the field with its full Life.</summary>
    private byte RetailTake(TutorialWaveDefinition wave, TutorialEnemyIdentity enemy, bool member)
    {
        if (!wave.Enemies.Contains(enemy))
            throw new InvalidOperationException("A retail body is not part of the First Battle's current wave.");
        if (!_retailFreeRoles.TryDequeue(out var role) || _retailRoleState[role] != RoleFree)
            throw new InvalidOperationException("The First Battle has no free enemy role.");
        _retailRoleState[role] = RoleFielded;
        _retailMember[role] = member;
        _enemyIdentities[role] = enemy;
        _health[role] = member ? TutorialOpeningSquads.SubordinateLogicalHealth : TutorialStageCodec.InitialHealth;
        _activeEnemies[role] = true;
        return role;
    }

    /// <summary>Event 33 for a role on the field or fallen; the role is free again, the longest free taken first.</summary>
    private void RetailRelease(int sequence, List<byte[]> packets, byte role)
    {
        if (_retailRoleState[role] == RoleFree)
            return;
        packets.Add(TutorialRetailWaves.BuildRelease(sequence, role));
        _retailRoleState[role] = RoleFree;
        _retailMember[role] = false;
        _enemyIdentities[role] = null;
        _activeEnemies[role] = false;
        _health[role] = 0;
        _retailFreeRoles.Enqueue(role);
    }

    /// <summary>
    /// The enemy withdraws by time: every body on the field is released and taken off the attempt (no K.O.), then #14 and on.
    /// </summary>
    private void RetailRetreat(int sequence, List<byte[]> packets)
    {
        if (_retailRetreated || Phase != TutorialMissionPhase.OpeningWaves || _progress.CurrentWave is not { } wave ||
            !_progress.TryAcceptObservation(out var elapsed))
            return;
        for (var role = TutorialRetailWaves.FirstEnemyRole; role <= TutorialRetailWaves.LastEnemyRole; role++)
            if (_retailRoleState[role] == RoleFielded)
                RetailRelease(sequence, packets, role);
        foreach (var enemy in wave.Enemies.ToArray())
            _progress.EnemyDefeatedAt(WaveEpoch, enemy, creditedToPlayer: false, elapsed);
        if (Phase == TutorialMissionPhase.NormalAttack)
            ScheduleRetailRetreat();
    }

    /// <summary>The end by the captain's fall.</summary>
    private void ScheduleRetailCaptainFallen()
    {
        var fall = _progress.FinishedElapsed ?? TimeSpan.Zero;
        var end = TutorialRetailWaves.CaptainEndAt(fall) - fall;
        var free = _scheduleOffset;
        _scheduleOffset = end;
        Add(CueKind.SpawnWave, (ushort)TutorialRetailAction.CaptainFallen);
        _scheduleOffset = end + TutorialRetailWaves.CaptainEndLineWait;
        if (free > _scheduleOffset)
            _scheduleOffset = free;
    }

    /// <summary>
    /// The end moment after the captain's fall: event 33 for every enemy role still on the client's records, the standing ones first, then
    /// the fallen with his body among them.
    /// </summary>
    private void RetailCaptainFallen(int sequence, List<byte[]> packets)
    {
        foreach (var state in new[] { RoleFielded, RoleFallen })
            for (var role = TutorialRetailWaves.FirstEnemyRole; role <= TutorialRetailWaves.LastEnemyRole; role++)
                if (_retailRoleState[role] == state)
                    RetailRelease(sequence, packets, role);
    }

    /// <summary>The ruler leaves the field: event 33 for his role (126); his hits no longer count.</summary>
    private void RetailRulerLeaves(int sequence, List<byte[]> packets)
    {
        if (_retailRulerAway)
            return;
        packets.Add(TutorialRetailWaves.BuildRelease(sequence, RulerRole));
        _retailRulerAway = true;
        _health[RulerRole] = 0;
    }

    /// <summary>
    /// The ruler takes the field again at his place: event 15 then event 29 for object 2 with his role 126, before #97 names him.
    /// </summary>
    private void RetailRulerReturns(int sequence, List<byte[]> packets)
    {
        if (!_retailRulerAway)
            return;
        packets.Add(TutorialRetailWaves.BuildRearm(sequence, TutorialRetailWaves.RulerObject));
        packets.Add(TutorialNpcGroupCodec.Build(sequence, new(TutorialRetailWaves.RulerObject, 10, 125, 125, 0), [], RulerRole,
            TutorialStageCodec.InitialHealth, TutorialStageCodec.InitialHealth));
        _retailRulerAway = false;
        _health[RulerRole] = TutorialStageCodec.InitialHealth;
    }
}
