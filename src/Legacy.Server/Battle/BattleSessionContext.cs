using System.Net;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

public enum BattleSessionPhase
{
    Connected,
    Authenticated,
    Ready,
    Bootstrapped,
    ResourcesCommitted,
    StagePresented,
    Active,
    Completed
}

public readonly record struct TutorialDamageResult(
    ushort RemainingHealth,
    bool KnockedOut,
    ushort KnockoutCount,
    bool Victory);

public enum TutorialBattleOutcome
{
    None,
    Victory,
    TimedOut
}

public sealed class BattleSessionContext
{
    private const uint HeartbeatTickInterval = 870;
    private readonly ushort[] _roleHealth = new ushort[TutorialStageCodec.LastHostileRole + 1];
    private uint? _lastWorldEventSequence;
    private ushort? _lastWorldEventTick;
    private ulong _acceptedWorldEventTicks;
    private ulong _nextHeartbeatTick = HeartbeatTickInterval;
    private ushort _knockoutCount;
    private bool _tutorialStateInitialized;
    private readonly TimeProvider _timeProvider;
    private long? _tutorialStartedAt;
    private TimeSpan? _victoryAchievedAt;
    private Guid _attemptId;
    private readonly bool[] _observedMotions = new bool[256];
    private int _motionDiagnosticCount;
    private int _playerCombatTraceCount;
    private readonly bool[] _tracedNpcRoles = new bool[256];
    private int _npcMotionTraceCount;
    private (byte Motion, byte Previous, byte Flags, uint Value)? _lastTracedMotion;

    public BattleSessionContext(long connectionId, IPAddress remoteAddress, TimeProvider? timeProvider = null,
        bool traceTutorialActions = false)
    {
        if (connectionId <= 0)
            throw new ArgumentOutOfRangeException(nameof(connectionId));
        ArgumentNullException.ThrowIfNull(remoteAddress);
        ConnectionId = connectionId;
        RemoteAddress = remoteAddress;
        _timeProvider = timeProvider ?? TimeProvider.System;
        DetailedActionTraceEnabled = traceTutorialActions;
    }

    public long ConnectionId { get; }
    public IPAddress RemoteAddress { get; }
    public BattleSessionPhase Phase { get; private set; }
    public BattleAdmission? Admission { get; private set; }
    public byte[] LoginToken { get; private set; } = [];
    public int LastSequence { get; private set; }
    public ushort KnockoutCount => _knockoutCount;
    public TutorialBattleOutcome Outcome { get; private set; }
    public TutorialAttemptResult? Result { get; private set; }
    public bool DetailedActionTraceEnabled { get; }
    internal TutorialMissionRuntime? Mission { get; private set; }
    public bool IsTutorialFlowPreview => Mission is not null;
    public TimeSpan? TutorialElapsedTime => Result?.Elapsed ??
        (_tutorialStartedAt.HasValue ? _timeProvider.GetElapsedTime(_tutorialStartedAt.Value) : null);
    public int LastWorldEventSequence => unchecked((int)(_lastWorldEventSequence ?? (uint)LastSequence));
    public TimeSpan? RemainingTutorialTime
    {
        get
        {
            if (Phase != BattleSessionPhase.Active || !_tutorialStartedAt.HasValue || Campaign is not null)
                return null;
            // testing.progression retail: a quest battle keeps its own time limit (Battle.Scenario.QuestMissionRuntime).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(this, out _)) return null;
            if (Mission is not null) return Mission.RemainingTime;
            var remaining = TimeSpan.FromSeconds(TutorialBattleBootstrapCodec.FirstBattleTimeLimitSeconds) -
                _timeProvider.GetElapsedTime(_tutorialStartedAt.Value);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
    // testing.progression retail: 8:00 ends the First Battle with Grade A, not with a failure (TutorialMissionRuntime.RetailGrade.cs).
    public bool HasTutorialTimedOut => Legacy.Server.Configuration.ProgressionRules.Retail && Mission is not null ? false : Campaign is null && Phase == BattleSessionPhase.Active && !_victoryAchievedAt.HasValue &&
        (Mission?.HasTimedOut == true || RemainingTutorialTime == TimeSpan.Zero);

    /// <summary>
    /// testing.battleTell live: the place of this connection once its client has appeared in the battle (Game.BattleTell).
    /// </summary>
    internal Game.BattleTellSeat? TellSeat { get; set; }

    /// <summary>The Campaign battle this session plays, or null for the tutorial.</summary>
    public CampaignBattlePlan? Campaign { get; private set; }

    internal void ConfigureCampaign(CampaignBattlePlan plan)
    {
        if (Phase != BattleSessionPhase.Bootstrapped || Campaign is not null || Mission is not null)
            throw new InvalidOperationException("A Campaign battle is configured once at bootstrap.");
        Campaign = plan ?? throw new ArgumentNullException(nameof(plan));
        CampaignRuntime = new CampaignBattleRuntime(plan);
    }

    /// <summary>Health and K.O.s of the Campaign battle's participants; null for the tutorial.</summary>
    internal CampaignBattleRuntime? CampaignRuntime { get; private set; }
    internal BattleMusouGauge? CampaignMusou { get; set; }
    public TimeSpan? NextScheduledUpdate
    {
        get
        {
            // testing.progression retail: a quest battle wakes for its phases, texts, the player's recovery and its end
            // (Battle.Scenario.QuestMissionRuntime).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(this, out var quest)) return Phase == BattleSessionPhase.Active ? quest.NextDelay : null;
            var deadline = RemainingTutorialTime;
            var cue = Phase == BattleSessionPhase.Active ? Mission?.NextCueDelay : null;
            if (HasTutorialTimedOut) return TimeSpan.Zero;
            return deadline is null ? cue : cue is null || deadline <= cue ? deadline : cue;
        }
    }
    public bool IsTutorialVictoryReady =>
        Phase == BattleSessionPhase.Active &&
        _victoryAchievedAt.HasValue;

    public bool TryAuthenticate(
        BattleAdmission admission,
        ReadOnlySpan<byte> token,
        int sequence)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (Phase != BattleSessionPhase.Connected ||
            token.Length != Login.LoginTicketRegistry.TokenLength ||
            sequence <= 0)
            return false;
        if (Legacy.Server.Game.BanEnforcement.Active && Legacy.Server.Game.BanEnforcement.RefusesBattle(ConnectionId, admission)) return false;
        Admission = admission;
        _attemptId = Guid.NewGuid();
        LoginToken = token.ToArray();
        LastSequence = sequence;
        Phase = BattleSessionPhase.Authenticated;
        return true;
    }

    internal void ConfigureMissionPreview(string clientSha256, Character character)
    {
        if (Phase != BattleSessionPhase.Bootstrapped || Mission is not null)
            throw new InvalidOperationException("Tutorial flow must be configured once at bootstrap.");
        var weapon = character.Weapons.SingleOrDefault(item => item.Id == character.EquippedWeaponInstanceId)
            ?? throw new InvalidDataException("The first battle has no equipped weapon.");
        if (weapon.CatalogId != character.WeaponId)
            throw new InvalidDataException("Equipped tutorial weapon catalog and instance differ.");
        Mission = new TutorialMissionRuntime(clientSha256, weapon, _timeProvider);
    }

    internal IReadOnlyList<byte[]> PollMission(int sequence)
    {
        if (Phase != BattleSessionPhase.Active || Mission is null) return [];
        var packets = Mission.Poll(sequence);
        SynchronizeMissionOutcome();
        return packets;
    }

    internal void ObserveMissionAction(int batchRevision, ClientActionEvent action)
    {
        if (Phase != BattleSessionPhase.Active || Mission is null) return;
        Mission.ObserveAction(batchRevision, action);
        SynchronizeMissionOutcome();
    }

    private void SynchronizeMissionOutcome()
    {
        if (Mission is null) return;
        _knockoutCount = Mission.KnockoutCount;
        // testing.progression retail: an end by time is held as a won attempt, at 8:00.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Mission.RetailEnding is not null) _victoryAchievedAt ??= Mission.FinishedElapsed; else
        if (Mission.IsVictory) _victoryAchievedAt ??= Mission.FinishedElapsed;
    }

    public bool TryAdvance(
        BattleSessionPhase expected,
        BattleSessionPhase next,
        int sequence)
    {
        if (Phase != expected || (int)next <= (int)expected || sequence <= LastSequence)
            return false;
        if (next == BattleSessionPhase.Active && !_tutorialStateInitialized)
            return false;
        LastSequence = sequence;
        Phase = next;
        // Loading and handshake time do not spend the eight-minute mission budget.
        if (next == BattleSessionPhase.Active)
        {
            _tutorialStartedAt = _timeProvider.GetTimestamp();
            Mission?.Begin();
        }
        return true;
    }

    public bool TryAcceptResourceBatch(int sequence)
    {
        if (Phase != BattleSessionPhase.Bootstrapped || sequence <= LastSequence)
            return false;
        LastSequence = sequence;
        return true;
    }

    public bool TryInitializeTutorialState()
    {
        if (Phase != BattleSessionPhase.StagePresented || _tutorialStateInitialized)
            return false;
        Array.Fill(_roleHealth, TutorialStageCodec.InitialHealth);
        _tutorialStateInitialized = true;
        return true;
    }

    public bool TryAcceptWorldEvent(
        uint sequence,
        ushort tick,
        out bool shouldAcknowledge)
    {
        shouldAcknowledge = false;
        if (!_tutorialStateInitialized ||
            Phase is not (BattleSessionPhase.StagePresented or BattleSessionPhase.Active))
        {
            return false;
        }
        if (_lastWorldEventSequence.HasValue)
        {
            var sequenceAdvance = unchecked(sequence - _lastWorldEventSequence.Value);
            if (sequenceAdvance == 0 || sequenceAdvance >= 0x80000000u)
                return false;
            var tickAdvance = unchecked((ushort)(tick - _lastWorldEventTick!.Value));
            if (tickAdvance >= 0x8000)
                return false;
            _acceptedWorldEventTicks += tickAdvance;
        }
        else
        {
            _acceptedWorldEventTicks = tick;
        }
        _lastWorldEventSequence = sequence;
        _lastWorldEventTick = tick;
        // Only sequence/tick high-water marks are retained.
        if (Phase == BattleSessionPhase.Active &&
            _acceptedWorldEventTicks >= _nextHeartbeatTick)
        {
            shouldAcknowledge = true;
            _nextHeartbeatTick = _acceptedWorldEventTicks +
                HeartbeatTickInterval - _acceptedWorldEventTicks % HeartbeatTickInterval;
        }
        return true;
    }

    public bool TryApplyTutorialHit(
        byte attackerRole,
        byte targetRole,
        out TutorialDamageResult result)
    {
        result = default;
        if (Mission is not null)
        {
            if (Phase != BattleSessionPhase.Active) return false;
            var applied = Mission.TryHit(attackerRole, targetRole, out result);
            SynchronizeMissionOutcome();
            return applied;
        }
        if (Phase != BattleSessionPhase.Active ||
            !_tutorialStartedAt.HasValue || _victoryAchievedAt.HasValue ||
            !_tutorialStateInitialized ||
            attackerRole > TutorialStageCodec.LastHostileRole ||
            targetRole > TutorialStageCodec.LastHostileRole ||
            _roleHealth[attackerRole] == 0 ||
            _roleHealth[targetRole] == 0)
        {
            return false;
        }
        var elapsed = _timeProvider.GetElapsedTime(_tutorialStartedAt.Value);
        if (elapsed >= TimeSpan.FromSeconds(TutorialBattleBootstrapCodec.FirstBattleTimeLimitSeconds))
            return false;
        var friendlyAttack = TutorialStageCodec.IsFriendly(attackerRole) &&
            TutorialStageCodec.IsHostile(targetRole);
        var hostileAttack = TutorialStageCodec.IsHostile(attackerRole) &&
            TutorialStageCodec.IsFriendly(targetRole);
        if (!friendlyAttack && !hostileAttack)
            return false;
        var damage = attackerRole == TutorialStageCodec.PlayerRole ? 400 : 120;
        var minimum = TutorialStageCodec.IsFriendly(targetRole) ? 1 : 0;
        var remaining = Math.Max(minimum, _roleHealth[targetRole] - damage);
        _roleHealth[targetRole] = checked((ushort)remaining);
        var knockedOut = remaining == 0;
        if (knockedOut && TutorialStageCodec.IsHostile(targetRole))
            _knockoutCount++;
        var victory = _knockoutCount == TutorialStageCodec.HostileCount;
        // Decide against the same timestamp used to accept this hit.
        if (victory)
            _victoryAchievedAt = elapsed;
        result = new TutorialDamageResult(
            checked((ushort)remaining),
            knockedOut,
            _knockoutCount,
            victory);
        return true;
    }

    public bool TryCompleteTutorial()
    {
        // testing.progression retail: the grade and 64:02 wait for the closing lines and the pause after them.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Mission is { RetailClosing: true }) return false;
        if (Phase != BattleSessionPhase.Active || !_victoryAchievedAt.HasValue)
            return false;
        FreezeResult(TutorialBattleOutcome.Victory, _victoryAchievedAt.Value);
        return true;
    }

    /// <summary>The session's clock (a quest battle's runtime runs on it).</summary>
    internal TimeProvider Clock => _timeProvider;

    /// <summary>A quest battle has ended (64:02 is being sent): no further world events are accepted.</summary>
    internal bool TryFinishQuest()
    {
        if (Phase != BattleSessionPhase.Active)
            return false;
        Phase = BattleSessionPhase.Completed;
        return true;
    }

    /// <summary>The Campaign battle has ended (64:02 is being sent): no further world events are accepted.</summary>
    internal bool TryFinishCampaign()
    {
        if (Phase != BattleSessionPhase.Active || Campaign is null)
            return false;
        Phase = BattleSessionPhase.Completed;
        return true;
    }

    public bool TryTimeoutTutorial()
    {
        if (!HasTutorialTimedOut)
            return false;
        FreezeResult(TutorialBattleOutcome.TimedOut,
            TimeSpan.FromSeconds(TutorialBattleBootstrapCodec.FirstBattleTimeLimitSeconds));
        return true;
    }

    /// <summary>Bounded trace of the hits that name the local player, in either direction.</summary>
    public bool TryTracePlayerCombat(ClientCombatEvent combat)
    {
        if (Phase != BattleSessionPhase.Active ||
            (combat.AttackerRole != TutorialStageCodec.PlayerRole &&
             combat.TargetRole != TutorialStageCodec.PlayerRole))
            return false;
        return _playerCombatTraceCount++ < 64;
    }

    /// <summary>One line for each non-player role that ever reports an action, bounded to 64 roles.</summary>
    public bool TryTraceNpcMotion(ClientActionEvent action)
    {
        if (Phase != BattleSessionPhase.Active || action.Role == TutorialStageCodec.PlayerRole ||
            _tracedNpcRoles[action.Role] || _npcMotionTraceCount >= 64)
            return false;
        _tracedNpcRoles[action.Role] = true;
        _npcMotionTraceCount++;
        return true;
    }

    public bool TryObserveLocalMotion(ClientActionEvent action)
    {
        if (Phase != BattleSessionPhase.Active || HasTutorialTimedOut || _victoryAchievedAt.HasValue ||
            action.Role != TutorialStageCodec.PlayerRole)
            return false;
        if (DetailedActionTraceEnabled)
        {
            var key = (action.Motion, action.PreviousMotion, action.Flags, action.ActionValue);
            if (_motionDiagnosticCount >= 512 || _lastTracedMotion == key)
                return false;
            _lastTracedMotion = key;
        }
        else
        {
            if (_motionDiagnosticCount >= 32 || _observedMotions[action.Motion])
                return false;
            _observedMotions[action.Motion] = true;
        }
        _motionDiagnosticCount++;
        return true;
    }

    private void FreezeResult(TutorialBattleOutcome outcome, TimeSpan elapsed)
    {
        var admission = Admission ?? throw new InvalidOperationException("Battle has no admission.");
        // testing.progression retail: the grade of the end, S 7 or A 6 (TutorialRetailGrade), on a won attempt.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && outcome == TutorialBattleOutcome.Victory && Mission?.RetailEvaluation is { } grade) Result = new TutorialAttemptResult(_attemptId, admission.AccountId, admission.CharacterId, admission.Generation, admission.SourceConnectionId, TutorialAttemptOutcome.Victory, elapsed, _knockoutCount, grade); else
        Result = new TutorialAttemptResult(_attemptId, admission.AccountId, admission.CharacterId,
            admission.Generation, admission.SourceConnectionId,
            outcome == TutorialBattleOutcome.Victory
                ? TutorialAttemptOutcome.Victory : TutorialAttemptOutcome.TimedOut,
            elapsed, _knockoutCount, outcome == TutorialBattleOutcome.Victory ? (ushort)1 : (ushort)0);
        Phase = BattleSessionPhase.Completed;
        Outcome = outcome;
    }
}
