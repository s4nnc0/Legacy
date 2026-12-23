using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The step of a quest battle's authored phases (<see cref="QuestMissionRuntime"/>).</summary>
internal enum QuestPhase : byte
{
    /// <summary>Phase 0: the opening squads (CAPF byte 18 = 0).</summary>
    Opening = 0,

    /// <summary>Phase 1: the officers' formations.</summary>
    Officers = 1,

    /// <summary>Phase 1′: the same formations again after the first ones withdrew or fell.</summary>
    OfficersAgain = 2,

    /// <summary>Phase 2: the thirty squads (and later the commander).</summary>
    Troops = 3,

    /// <summary>545: the garrison of a base the enemies took (QuestMissionRuntime.Bases.cs); its fall drops nothing.</summary>
    Garrison = 4,
}

/// <summary>How a quest battle ended.</summary>
internal enum QuestEnding : byte
{
    None,

    /// <summary>The goal (200 K.O.s of the player) within the time limit: grade S.</summary>
    Goal,

    /// <summary>The time limit: "Quest complete" too, grade A.</summary>
    TimeUp,

    /// <summary>
    /// A city quest's event of success before the limit (quest 7: the fourth bandit chief fell): graded by the seconds left.
    /// </summary>
    EventSuccess,

    /// <summary>A city quest's event of failure before the limit (quest 7: A Zhi fell): grade 0.</summary>
    EventFailure,
}

/// <summary>
/// Quest 574's battle (mode 9, CAPF 741, 13:00) under <see cref="Configuration.ProgressionTestingRule.Retail"/>: the authored phases with
/// no return of the fallen after 40 s, the player's counters, the commander and the end.
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>The roles of the enemies: 1..125 (0 is the player; the commander takes 126).</summary>
    internal const byte FirstEnemyRole = 1, LastEnemyRole = 125, CommanderRole = 126;

    internal const ushort Goal = 200, HalfGoal = 100;

    internal const ushort StartText = 0, CommanderSeen = 30, CommanderGoalText = 31, HundredText = 32, GoalReachedText = 33,
        CommanderHundredText = 34, CompleteText = 40, TimeUpText = 48, TimeUpCloseText = 49, CommanderObjective = 54, StartObjective = 79;

    internal const ushort GoalText = 28, GoalObjective = 53;

    /// <summary>The officers still standing withdraw this long after they came, only while no Attack Upgrade was applied.</summary>
    internal static readonly TimeSpan WithdrawAfter = TimeSpan.FromSeconds(45.5);
    internal static readonly TimeSpan RepeatWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Only a fallback: the thirty squads this long after the repeated officers fell when the lesson has not released them.
    /// </summary>
    internal static readonly TimeSpan TroopsWait = TimeSpan.FromSeconds(31.6);
    /// <summary>#34 after the commander came.</summary>
    internal static readonly TimeSpan CommanderCountWait = TimeSpan.FromSeconds(68.8);
    internal static readonly TimeSpan GoalTerminalWait = TimeSpan.FromSeconds(11);
    internal static readonly TimeSpan TerminalWait = TimeSpan.FromSeconds(5.5);

    /// <summary>A text the client shows on its HUD queue, one at a time (<see cref="TutorialRetailGrade.ClientTextTime"/>).</summary>
    internal static TimeSpan TextTime => TutorialRetailGrade.ClientTextTime;

    private const byte RoleFree = 0, RoleFielded = 1, RoleFallen = 2;
    private const ushort LeaderLife = TutorialStageCodec.InitialHealth, MemberLife = TutorialOpeningSquads.SubordinateLogicalHealth;
    private const ushort LeaderWire = TutorialRetailWaves.SoldierLeaderMaximum, MemberWire = TutorialOpeningSquads.SubordinateHealth;

    private readonly TimeProvider _clock;
    private readonly QuestBattleTable.Row _battle;
    private readonly ushort[] _life = new ushort[128];
    private readonly byte[] _roleState = new byte[128];
    private readonly bool[] _member = new bool[128];
    private readonly ushort[] _objectOf = new ushort[128];
    private readonly ushort[] _prototypeOf = new ushort[128];
    private readonly QuestPhase[] _phaseOf = new QuestPhase[128];
    private readonly Queue<byte> _freeRoles = new(Enumerable.Range(FirstEnemyRole, LastEnemyRole - FirstEnemyRole + 1).Select(role => (byte)role));
    private readonly HashSet<ushort> _fielded = [];
    private readonly Queue<QuestBattleCapf.Row> _pendingTroops = new();
    private readonly List<(TimeSpan Due, byte[] Packet, bool Paced)> _texts = [];
    private long _startedAt;
    private bool _begun;
    private int _standing;
    private TimeSpan? _officersDue, _withdrawDue, _repeatDue, _troopsDue, _commanderDue, _commanderCountDue, _bannerDue, _terminalDue;
    private TimeSpan _textFree;
    private long? _fellAt;
    private bool _fallPending, _musouFull, _commanderOut, _commanderGone;

    internal QuestMissionRuntime(QuestBattleTable.Row battle, TimeProvider clock)
    {
        _battle = battle ?? throw new ArgumentNullException(nameof(battle));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        // 574's phases, 545's lesson (QuestMissionRuntime.Bases.cs) and 546's (QuestMissionRuntime.Obtaining.cs) are run here.
        if (UseCity(battle)) { } else
        // testing.progression retail: an Instructor's Courtyard quest's battle (QuestMissionRuntime.Courtyard.cs).
        if (UseCourtyard(battle)) { } else
        if (battle.Task != QuestBattleTable.Flasks.Task && battle.Task != QuestBattleTable.Bases.Task && battle.Task != QuestBattleTable.Items.Task)
            throw new ArgumentOutOfRangeException(nameof(battle), "Only quest 574's, 545's and 546's battles are run here.");
        _life[TutorialStageCodec.PlayerRole] = TutorialStageCodec.InitialHealth;
    }

    internal QuestBattleTable.Row Battle => _battle;
    internal QuestPhase Phase { get; private set; } = QuestPhase.Opening;
    internal QuestEnding Ending { get; private set; }
    internal ushort Knockouts { get; private set; }
    internal int Withdrawals { get; private set; }
    internal int Occupied { get; private set; }
    internal int Upgrades { get; private set; }
    internal TimeSpan? EndedAt { get; private set; }
    internal bool Terminal { get; private set; }
    internal bool CommanderOnField => _commanderOut && !_commanderGone;
    internal bool CommanderFallen => _commanderGone;
    internal int MusouApprovals { get; private set; }

    /// <summary>The prototype of the last leader that fell; 0 before any.</summary>
    internal ushort LastFallenLeaderPrototype { get; private set; }

    /// <summary>Raised once when the officers' formations take the field (lesson #8 ends there).</summary>
    internal event Action? OfficersAppeared;

    /// <summary>The grade of the end: S 7 for the goal, A 6 for the limit; 0 while the battle runs.</summary>
    internal byte Evaluation => IsCourtyard ? CourtyardEvaluation : IsCity ? CityEvaluation : IsBases ? BasesEvaluation : IsItems ? ItemsEvaluation : Ending switch { QuestEnding.Goal => TutorialRetailGrade.S, QuestEnding.TimeUp => TutorialRetailGrade.A, _ => (byte)0 };

    internal TimeSpan Elapsed => _begun ? _clock.GetElapsedTime(_startedAt) : TimeSpan.Zero;

    /// <summary>The enemy roles standing now.</summary>
    internal IReadOnlyList<byte> StandingRoles =>
        [.. Enumerable.Range(1, 126).Where(role => _roleState[role] == RoleFielded && _life[role] > 0).Select(role => (byte)role)];

    internal int Standing => _standing;

    /// <summary>02:07's answer: the opening handshake only (the actors come with 02:08's answer, as in the First Battle).</summary>
    internal IReadOnlyList<byte[]> BuildStartup() => TutorialStageCodec.BuildOpeningHandshake();

    /// <summary>02:08's answer: event 32 for the player at object 3's place, event 31, phase 0, event 43; the clock starts.</summary>
    internal IReadOnlyList<byte[]> BuildPlayerReady(int sequence)
    {
        if (_begun)
            return [];
        _begun = true;
        _startedAt = _clock.GetTimestamp();
        // 545: its own start, the officer 516 and the fall lesson (QuestMissionRuntime.Bases.cs).
        if (IsBases)
            return BasesPlayerReady(sequence);
        // 546: its own start, the squads and the crates' lesson (QuestMissionRuntime.Obtaining.cs).
        if (IsItems)
            return ItemsPlayerReady(sequence);
        if (IsCity)
            return CityPlayerReady(sequence);
        // An Instructor's Courtyard quest: its own start (QuestMissionRuntime.Courtyard.cs).
        if (IsCourtyard)
            return CourtyardPlayerReady(sequence);
        var player = QuestBattleCapf.Player;
        var packets = new List<byte[]>
        {
            QuestBattleCodec.BuildParticipant(sequence, 0, player.Object, TutorialStageCodec.InitialHealth, player.X, player.Z, player.Heading,
                TutorialStageCodec.PlayerRole),
            TutorialStageCodec.BuildLocalActorAuthorization(sequence),
        };
        // The enemies' morale 0 before the first event 29 (QuestMissionRuntime.Morale.cs).
        SetEnemyMorale(sequence, packets, QuestPhase.Opening);
        Field(sequence, packets, QuestBattleCapf.Opening, QuestPhase.Opening);
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, StartText, _battle), paced: true);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 65, StartObjective, _battle), paced: false);
        return packets;
    }

    /// <summary>The next moment a poll has something to send; null while nothing waits.</summary>
    internal TimeSpan? NextDelay
    {
        get
        {
            if (!_begun || Terminal)
                return null;
            var now = Elapsed;
            TimeSpan? next = null;
            foreach (var due in new[] { _officersDue, _withdrawDue, _repeatDue, _troopsDue, _commanderDue, _commanderCountDue, _bannerDue, _terminalDue, LessonNextDue, BasesNextDue, ItemsNextDue, CityNextDue, CourtyardNextDue })
                if (due is { } at && (next is null || at < next))
                    next = at;
            // Only the first paced text can go next (DrainTexts keeps their order; a later one may be due earlier).
            var pacedSeen = false;
            foreach (var (due, _, paced) in _texts)
            {
                if (paced && pacedSeen)
                    continue;
                pacedSeen |= paced;
                var at = paced && _textFree > due ? _textFree : due;
                if (next is null || at < next)
                    next = at;
            }
            if (Ending == QuestEnding.None && (next is null || TimeSpan.FromSeconds(_battle.TimeLimitSeconds) < next))
                next = TimeSpan.FromSeconds(_battle.TimeLimitSeconds);
            if (_fellAt is { } fell)
            {
                var revive = TutorialRetailFall.ReviveWait - _clock.GetElapsedTime(fell) + now;
                if (next is null || revive < next)
                    next = revive;
            }
            // The special item's next period (QuestMissionRuntime.ItemEffects.cs).
            if (RetailItemsNextDelay is { } items && (next is null || now + items < next))
                next = now + items;
            return next is null ? null : next.Value > now ? next.Value - now : TimeSpan.Zero;
        }
    }

    /// <summary>A hit the client reported: true when it was taken (the packets of its consequence added).</summary>
    internal bool TryHit(int sequence, byte attacker, byte target, List<byte[]> packets)
    {
        // testing.progression retail: the move the client reported with this hit (QuestMissionRuntime.RetailDamage.cs).
        var retailHit = TakeRetailHit();
        // After the goal the player's hits still count until the grade; after the limit, and the enemies' hits after any end, nothing.
        if (!_begun || Terminal || Ending is QuestEnding.TimeUp or QuestEnding.EventSuccess or QuestEnding.EventFailure || attacker >= 128 || target >= 128 || _life[attacker] == 0 || _life[target] == 0)
            return false;
        var friendly = attacker == TutorialStageCodec.PlayerRole && IsEnemy(target);
        var hostile = IsEnemy(attacker) && target == TutorialStageCodec.PlayerRole && _fellAt is null && Ending == QuestEnding.None;
        if (!friendly && !hostile)
            return false;
        var remaining = Math.Max(0, _life[target] - (friendly ? 400 : 120));
        // testing.progression retail: the hit by the NPC stats formula, 400 / 120 where none applies; a move of power 0 is not taken
        // (QuestMissionRuntime.RetailDamage.cs).
        remaining = RetailRemaining(attacker, target, friendly, retailHit, remaining);
        if (remaining < 0)
            return false;
        _life[target] = checked((ushort)remaining);
        if (hostile)
        {
            packets.Add(TutorialStageCodec.BuildHealth(sequence, target, TutorialPlayerHealth.ToWire(target, (ushort)remaining), maximumRole: 127));
            if (remaining == 0)
            {
                _fellAt = _clock.GetTimestamp();
                _fallPending = true;
                Withdrawals++;
                // No period of the special item while the player is down (QuestMissionRuntime.ItemEffects.cs).
                RetailItemsDown();
            }
            return true;
        }
        // A Courtyard quest: the player's hit on an NPC while a tower is aimed resets the panel, event 56 = 0x100
        // (QuestMissionRuntime.CourtyardTowers.cs).
        if (IsCourtyard)
            CourtyardAimOff(sequence, packets);
        // A city quest with officers: the first hit on A Zhi (QuestMissionRuntime.CityEvent.cs).
        if (IsCity)
            CityEventHit(target, sequence);
        packets.Add(TutorialStageCodec.BuildHealth(sequence, target, HealthWire(target, (ushort)remaining), maximumRole: 127));
        if (remaining > 0)
            return true;
        packets.Add(TutorialStageCodec.BuildDefeat(sequence, target, maximumRole: CommanderRole));
        if (target == CommanderRole)
        {
            _commanderGone = true;
            // Hua Tuo's Journal: the enemy NPC commander the player fells is a named enemy too (QuestMissionRuntime.ItemEffects.cs).
            RetailItemsAfterCommanderFall(attacker, sequence, packets);
            return true;
        }
        _roleState[target] = RoleFallen;
        _standing--;
        if (!_member[target])
            LastFallenLeaderPrototype = _prototypeOf[target];
        Knockouts++;
        // A city quest: the count on its own player object (CAPF 168's 2; QuestBattleCodec.City.cs).
        if (IsCity) packets.Add(QuestBattleCodec.BuildKnockoutCountOf(sequence, _city!.PlayerObject, Knockouts)); else
        // A Courtyard quest: the count on its own player object (CAPF 335's 3).
        if (IsCourtyard) packets.Add(QuestBattleCodec.BuildKnockoutCountOf(sequence, _courtyard!.Player.Object, Knockouts)); else
        packets.Add(TutorialStageCodec.BuildKnockoutCount(sequence, Knockouts, maximum: IsBases || IsItems ? BasesKnockoutMaximum : checked((ushort)QuestBattleCapf.Bodies)));
        // A leader fielded after phase 0 rolls its drop at its place (QuestMissionRuntime.Items.cs).
        DropOnFall(target, sequence, packets);
        // Hua Tuo's Journal: a named enemy's fall gives the holder Life (QuestMissionRuntime.ItemEffects.cs).
        RetailItemsAfterKnockout(target, sequence, packets);
        if (IsCity)
        {
            CityAfterKnockout(target, sequence, packets);
            return true;
        }
        // A Courtyard quest: a target base's fall and the squad's return; the time ends it (QuestMissionRuntime.Courtyard.cs).
        if (IsCourtyard)
        {
            CourtyardAfterKnockout(target, sequence, packets);
            return true;
        }
        // 545: the scolding, the captains and the squads' return; no goal of K.O.s (QuestMissionRuntime.Bases.cs).
        if (IsBases)
        {
            BasesAfterKnockout(target, sequence, packets);
            return true;
        }
        // 546: a squad's return; its end is the boxes, no goal of K.O.s (QuestMissionRuntime.Obtaining.cs).
        if (IsItems)
        {
            ItemsAfterKnockout(target);
            return true;
        }
        if (Knockouts == Goal)
        {
            if (LevelThreeReached)
                Reach(QuestEnding.Goal, sequence);
            else
                LessonTrace($"the 200th K.O. without Combo level 3 at {Elapsed.TotalSeconds:0.0} s: the battle goes on.");
        }
        AfterFall(sequence, packets);
        return true;
    }

    /// <summary>C2S 28: event 64 while the gauge is full by the server's view (after a recovery), once.</summary>
    internal bool AnswerMusouRequest(int sequence, List<byte[]> packets)
    {
        // testing.progression retail: with the battle's gauge every C2S 28 of the standing player gets event 64
        // (QuestMissionRuntime.PveMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && _pveMusou is { } pveMusou) return AnswerPveMusouRequest(pveMusou, sequence, packets);
        if (!_musouFull || _fellAt is not null || _life[TutorialStageCodec.PlayerRole] == 0 || Ending != QuestEnding.None)
            return false;
        packets.Add(TutorialRetailMusou.BuildApproval(sequence));
        _musouFull = false;
        MusouApprovals++;
        return true;
    }

    /// <summary>C2S 43: event 90 for every Musou finish of the payload.</summary>
    internal int AnswerMusouFinishes(ReadOnlySpan<byte> payload, int sequence, List<byte[]> packets)
    {
        var finishes = TutorialRetailMusou.CountFinishes(payload);
        for (var finish = 0; finish < finishes; finish++)
            packets.Add(TutorialRetailMusou.BuildRelease(sequence));
        return finishes;
    }

    /// <summary>What the time brings: the player's fall and recovery, the phases, the texts, the limit, the end.</summary>
    internal void Poll(int sequence, List<byte[]> packets)
    {
        if (!_begun || Terminal)
            return;
        var now = Elapsed;
        if (_fallPending)
        {
            packets.Add(TutorialRetailFall.BuildPlayerFall(sequence));
            _fallPending = false;
        }
        if (_fellAt is { } fell && _clock.GetElapsedTime(fell) >= TutorialRetailFall.ReviveWait)
        {
            // 545: the base's centre while the base is the player's (QuestMissionRuntime.Bases.cs).
            if (IsCity) packets.Add(CityRevive(sequence)); else
            // A Courtyard quest: its own start (QuestMissionRuntime.Courtyard.cs).
            if (IsCourtyard) packets.Add(CourtyardRevive(sequence)); else
            {
            var player = IsBases ? BasesReturnPlace : IsItems ? ItemsReturnPlace : QuestBattleCapf.Player;
            packets.Add(TutorialRetailFall.BuildRevive(sequence, (byte)(player.X / 10), (byte)(player.Z / 10), player.Heading, TutorialRetailFall.ReviveMode));
            }
            _life[TutorialStageCodec.PlayerRole] = TutorialStageCodec.InitialHealth;
            _fellAt = null;
            _musouFull = true;
            FlaskLevelsAfterReturn();
            // A Courtyard quest: the aimed tower reset after event 28, event 56 = 0x100 (QuestMissionRuntime.CourtyardTowers.cs).
            if (IsCourtyard)
                CourtyardAimOff(sequence, packets);
            if (Legacy.Server.Configuration.ProgressionRules.Retail) _pveMusou?.OnWithdrawn();
            // The special item's periods again from the recovery (QuestMissionRuntime.ItemEffects.cs).
            RetailItemsUp();
            // 545: the first return in the base brings the urns' lesson (QuestMissionRuntime.Bases.cs).
            if (IsBases)
                BasesAfterReturn(sequence);
        }
        if (Ending == QuestEnding.None && now >= TimeSpan.FromSeconds(_battle.TimeLimitSeconds))
            Reach(QuestEnding.TimeUp, sequence);
        // The Elixir's period and the Remedy's step; none once the end began (QuestMissionRuntime.ItemEffects.cs).
        RetailItemsPoll(sequence, packets);
        // The lesson's timers, then the texts whose time came (a line may bring the next phase's time), then the phases.
        LessonPoll(sequence, now, packets);
        DrainTexts(now, packets);
        // 545's place, timers and squads (QuestMissionRuntime.Bases.cs); 574's phases below never run for it.
        if (Ending == QuestEnding.None && IsBases)
            BasesPoll(sequence, now, packets);
        // 546's reminders, waiting drops and squads (QuestMissionRuntime.Obtaining.cs).
        if (Ending == QuestEnding.None && IsItems)
            ItemsPoll(sequence, now, packets);
        // A city quest's returning squads (QuestMissionRuntime.City.cs).
        if (Ending == QuestEnding.None && IsCity)
            CityPoll(sequence, now, packets);
        // A Courtyard quest's hints, garrisons and returning squads (QuestMissionRuntime.Courtyard.cs).
        if (Ending == QuestEnding.None && IsCourtyard)
            CourtyardPoll(sequence, now, packets);
        if (Ending == QuestEnding.None)
        {
            if (Due(ref _officersDue, now))
            {
                Phase = QuestPhase.Officers;
                // The officers' bodies (base 1) at morale 2 (QuestMissionRuntime.Morale.cs).
                SetEnemyMorale(sequence, packets, QuestPhase.Officers);
                Field(sequence, packets, QuestBattleCapf.Officers, QuestPhase.Officers);
                packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
                _withdrawDue = now + WithdrawAfter;
                OfficersAppeared?.Invoke();
                LessonOfficersCame();
            }
            if (Due(ref _withdrawDue, now) && Phase == QuestPhase.Officers && LessonAllowsWithdrawal)
            {
                for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
                    if (_roleState[role] == RoleFielded && _phaseOf[role] == QuestPhase.Officers)
                        Release(sequence, packets, role);
                _repeatDue = now + RepeatWait;
            }
            // The officers again only from their own phase: once the thirty squads came (ReleaseTroops) the repeat is over, and its
            // formations would find no five free roles (FieldOne).
            if (Due(ref _repeatDue, now) && Phase == QuestPhase.Officers && !_troopsReleased)
            {
                Phase = QuestPhase.OfficersAgain;
                SetEnemyMorale(sequence, packets, QuestPhase.OfficersAgain);
                Field(sequence, packets, QuestBattleCapf.Officers, QuestPhase.OfficersAgain);
                packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
            }
            if (Due(ref _troopsDue, now))
                ReleaseTroops(sequence, packets, now, "the fallback after the repeated officers");
            // The commander comes with the Level 3 lesson only (QuestMissionRuntime.Lessons.cs).
            if (Due(ref _commanderDue, now))
                FieldCommander(sequence, packets, now);
            if (Due(ref _commanderCountDue, now) && !_commanderGone)
                Text(now, QuestBattleCodec.BuildText(sequence, 0, CommanderHundredText, _battle), paced: true);
        }
        if (Due(ref _bannerDue, now))
            Text(now, QuestBattleCodec.BuildText(sequence, 0, CompleteText, _battle), paced: true);
        DrainTexts(now, packets);
        if (Due(ref _terminalDue, now))
            Terminal = true;
    }

    /// <summary>The goal or the limit: the counters stop, the closing texts and the end are scheduled.</summary>
    private void Reach(QuestEnding ending, int sequence)
    {
        if (Ending != QuestEnding.None)
            return;
        Ending = ending;
        var now = Elapsed;
        EndedAt = ending == QuestEnding.TimeUp ? TimeSpan.FromSeconds(_battle.TimeLimitSeconds) : now;
        _officersDue = _withdrawDue = _repeatDue = _troopsDue = _commanderDue = _commanderCountDue = null;
        // The lesson's unsent lines are dropped; the closing lines name their speaker (QuestMissionRuntime.Lessons.cs).
        LessonEnded();
        if (IsCity)
        {
            CityReach(now, sequence);
            return;
        }
        // A Courtyard quest: its success or failure lines and the grade (QuestMissionRuntime.Courtyard.cs).
        if (IsCourtyard)
        {
            CourtyardReach(now, sequence);
            return;
        }
        // 545: its own closing lines (QuestMissionRuntime.Bases.cs).
        if (IsBases)
        {
            BasesReach(ending, now, sequence);
            return;
        }
        // 546: its own closing lines (QuestMissionRuntime.Obtaining.cs).
        if (IsItems)
        {
            ItemsReach(ending, now, sequence);
            return;
        }
        if (ending == QuestEnding.Goal)
        {
            // #33, then the grade and 64:02 GoalTerminalWait after the goal, no #40.
            if (Lesson == QuestLesson.Hundreds)
            {
                ClosingText(now, GoalReachedText, sequence);
                ClosingText(now, ClosingLine, sequence);
                _terminalDue = now + GoalTerminalWait;
            }
            else
            {
                // Outside #54's phase (Level 3 applied after the 200th K.O., or the 200th K.O. while Level 3's lines still go).
                ClosingText(now, ClosingLine, sequence);
                _bannerDue = now + TextTime;
                _terminalDue = _bannerDue + TerminalWait;
            }
        }
        else
        {
            // #48, #49, "Quest complete!" (#40) as 573's #51, the grade TerminalWait after it.
            ClosingText(now, TimeUpText, sequence);
            ClosingText(now, TimeUpCloseText, sequence);
            _bannerDue = now + 2 * TextTime;
            _terminalDue = _bannerDue + TerminalWait;
        }
    }

    /// <summary>
    /// After a fall of an enemy body: the next phase's time once the current one stands no more, and phase 2's reinforcements.
    /// </summary>
    private void AfterFall(int sequence, List<byte[]> packets)
    {
        if (Ending != QuestEnding.None)
            return;
        var now = Elapsed;
        var left = StandingIn(Phase);
        if (Phase == QuestPhase.Opening && left == 0 && _officersDue is null)
            LessonOpeningCleared(sequence);
        else if (Phase == QuestPhase.Officers && left == 0 && _repeatDue is null)
        {
            _withdrawDue = null;
            _repeatDue = now + RepeatWait;
        }
        else if (Phase == QuestPhase.OfficersAgain && left == 0 && _troopsDue is null && !_troopsReleased)
            _troopsDue = now + TroopsWait;
        else if (Phase == QuestPhase.Troops)
            Reinforce(sequence, packets);
    }

    /// <summary>The thirty squads once.</summary>
    private void ReleaseTroops(int sequence, List<byte[]> packets, TimeSpan now, string by)
    {
        if (_troopsReleased || Ending != QuestEnding.None)
            return;
        _troopsReleased = true;
        _troopsDue = null;
        // The officers' phase is over.
        _withdrawDue = _repeatDue = null;
        Phase = QuestPhase.Troops;
        ReleaseFallen(sequence, packets);
        SetEnemyMorale(sequence, packets, QuestPhase.Troops);
        foreach (var row in QuestBattleCapf.Troops)
            _pendingTroops.Enqueue(row);
        Reinforce(sequence, packets);
        LessonTrace($"the thirty squads come ({by}) at {now.TotalSeconds:0.0} s, {Standing} bodies standing.");
    }

    /// <summary>The commander, participant 1 of team 1 (event 32, object 259, role 126), and #34's time.</summary>
    private void FieldCommander(int sequence, List<byte[]> packets, TimeSpan now)
    {
        if (_commanderOut)
            return;
        var commander = QuestBattleCapf.Commander;
        packets.Add(QuestBattleCodec.BuildParticipant(sequence, 1, commander.Object, TutorialStageCodec.InitialHealth, commander.X, commander.Z,
            commander.Heading, CommanderRole));
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        _life[CommanderRole] = TutorialStageCodec.InitialHealth;
        _roleState[CommanderRole] = RoleFielded;
        _commanderOut = true;
        _commanderCountDue = now + CommanderCountWait;
        LessonTrace($"the commander takes the field at {now.TotalSeconds:0.0} s.");
    }

    /// <summary>Phase 2's squads while five roles can be freed: the fallen are released first.</summary>
    private void Reinforce(int sequence, List<byte[]> packets)
    {
        var fielded = false;
        while (_pendingTroops.Count > 0)
        {
            if (_freeRoles.Count < QuestBattleCapf.Members)
            {
                if (_freeRoles.Count + FallenCount() < QuestBattleCapf.Members)
                    break;
                ReleaseFallen(sequence, packets);
            }
            var row = _pendingTroops.Dequeue();
            FieldOne(sequence, packets, row, QuestPhase.Troops);
            fielded = true;
        }
        if (fielded)
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>Groups take the field: event 33 for every fallen role, event 15 for an object fielded before, event 29 for each.</summary>
    private void Field(int sequence, List<byte[]> packets, IReadOnlyList<QuestBattleCapf.Row> rows, QuestPhase phase)
    {
        ReleaseFallen(sequence, packets);
        foreach (var row in rows)
            FieldOne(sequence, packets, row, phase);
    }

    private void FieldOne(int sequence, List<byte[]> packets, QuestBattleCapf.Row row, QuestPhase phase)
    {
        if (_freeRoles.Count < QuestBattleCapf.Members)
            ReleaseFallen(sequence, packets);
        if (_freeRoles.Count < QuestBattleCapf.Members)
            throw new InvalidOperationException($"Quest {_battle.Task}: no five free roles for object {row.Object}.");
        if (!_fielded.Add(row.Object))
            packets.Add(TutorialRetailWaves.BuildRearm(sequence, row.Object));
        var leader = Take(row, phase, member: false);
        var members = new byte[QuestBattleCapf.Members - 1];
        var combined = (int)LeaderLife;
        for (var index = 0; index < members.Length; index++)
        {
            members[index] = Take(row, phase, member: true);
            // A member's full Life in its event 37 scale (the client's maximum at the enemies' morale), as the First Battle sends it.
            combined += HealthWire(members[index], MemberLife);
        }
        packets.Add(TutorialNpcGroupCodec.Build(sequence, row.Spawn, members, leader, LeaderLife, checked((ushort)combined)));
    }

    private byte Take(QuestBattleCapf.Row row, QuestPhase phase, bool member)
    {
        var role = _freeRoles.Dequeue();
        if (_roleState[role] != RoleFree)
            throw new InvalidOperationException("A quest battle role was taken before its event 33.");
        _roleState[role] = RoleFielded;
        _member[role] = member;
        _objectOf[role] = row.Object;
        _prototypeOf[role] = row.Prototype;
        _phaseOf[role] = phase;
        _life[role] = member ? MemberLife : LeaderLife;
        _placed[role] = false;
        _standing++;
        return role;
    }

    private void ReleaseFallen(int sequence, List<byte[]> packets)
    {
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFallen)
                Release(sequence, packets, role);
    }

    /// <summary>
    /// Event 33 for a role on the field or fallen: free again, the longest free taken first; a standing body leaves without a K.O.
    /// </summary>
    private void Release(int sequence, List<byte[]> packets, byte role)
    {
        if (_roleState[role] == RoleFree)
            return;
        if (_roleState[role] == RoleFielded)
            _standing--;
        packets.Add(TutorialRetailWaves.BuildRelease(sequence, role));
        _roleState[role] = RoleFree;
        _member[role] = false;
        _life[role] = 0;
        _freeRoles.Enqueue(role);
    }

    private int FallenCount()
    {
        var count = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFallen)
                count++;
        return count;
    }

    private int StandingIn(QuestPhase phase)
    {
        var count = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && _phaseOf[role] == phase)
                count++;
        return count;
    }

    private bool IsEnemy(byte role) => role is >= FirstEnemyRole and <= LastEnemyRole && _roleState[role] == RoleFielded ||
        role == CommanderRole && _commanderOut && !_commanderGone;

    /// <summary>
    /// Event 37's Life: a leader's 1600 onto the soldier's 130, a member's 800 onto 97, at the enemies' morale (0: 43 / 32; 2: ×1,
    /// QuestMissionRuntime.Morale.cs), rounded up.
    /// </summary>
    private ushort HealthWire(byte role, ushort life)
    {
        // testing.progression retail: a body the formula judges in its own client scale (QuestMissionRuntime.RetailDamage.cs).
        if (RetailHealthWire(role, life) is { } retail)
            return retail;
        if (role == CommanderRole)
            return life;
        // 546's training officers (team 1) at their own team's morale (QuestMissionRuntime.Obtaining.cs).
        var member = AtMoraleOf(role, MemberWire);
        var leader = AtMoraleOf(role, LeaderWire);
        return _member[role]
            ? checked((ushort)((life * member + MemberLife - 1) / MemberLife))
            : checked((ushort)((life * leader + LeaderLife - 1) / LeaderLife));
    }

    private void Text(TimeSpan due, byte[] packet, bool paced)
    {
        if (_texts.Count >= 32)
            throw new InvalidOperationException("Quest battle text bound exceeded.");
        _texts.Add((due, packet, paced));
    }

    /// <summary>The texts whose time has come: a HUD text waits until the client has taken the one before it.</summary>
    private void DrainTexts(TimeSpan now, List<byte[]> packets)
    {
        // The paced texts in their order; an objective (not paced) goes at its time even behind a paced text that waits.
        var blocked = false;
        for (var index = 0; index < _texts.Count;)
        {
            var (due, packet, paced) = _texts[index];
            var at = paced && _textFree > due ? _textFree : due;
            if (paced && blocked || at > now)
            {
                blocked |= paced;
                index++;
                continue;
            }
            // #29's balloon names the commander (actor 259) by his object on the field; once he fell before it, the balloon is not sent.
            var speakerGone = _commanderGone && _lessonLines.TryGetValue(packet, out var spoken) && spoken.Text == QuestBattleCodec.CommanderLine &&
                !IsBases && !IsItems;
            LessonBeforeSent(packet, packets);
            if (!speakerGone)
                packets.Add(packet);
            if (paced)
                _textFree = at + TextTime;
            _texts.RemoveAt(index);
            LessonAfterSent(packet, at, packets);
        }
    }

    private static bool Due(ref TimeSpan? due, TimeSpan now)
    {
        if (due is not { } at || at > now)
            return false;
        due = null;
        return true;
    }
}
