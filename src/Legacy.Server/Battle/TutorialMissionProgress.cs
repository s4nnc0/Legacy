namespace Legacy.Server.Battle;

internal enum TutorialMissionPhase
{
    NotStarted, ApproachRuler, OpeningWaves, NormalAttack, Charge1, Charge2,
    Charge3, Charge4, Reinforcements, Captain, Complete, TimedOut
}

internal enum TutorialLesson { NormalAttack, Charge1, Charge2, Charge3, Charge4 }

// An authored squad may contain several enemies.
internal readonly record struct TutorialEnemyIdentity(ushort AuthoredObject, byte Member);

internal sealed class TutorialWaveDefinition
{
    public TutorialWaveDefinition(IReadOnlyList<TutorialEnemyIdentity> enemies)
    {
        ArgumentNullException.ThrowIfNull(enemies);
        if (enemies.Count is < 1 or > 127)
            throw new ArgumentOutOfRangeException(nameof(enemies));
        var copy = new TutorialEnemyIdentity[enemies.Count];
        var unique = new HashSet<TutorialEnemyIdentity>();
        for (var index = 0; index < copy.Length; index++)
        {
            var enemy = enemies[index];
            if (enemy.AuthoredObject is < 256 or >= 512 || enemy.Member > 8 || !unique.Add(enemy))
                throw new ArgumentException("A wave needs unique enemy-team squad members.", nameof(enemies));
            copy[index] = enemy;
        }
        Enemies = Array.AsReadOnly(copy);
    }

    public IReadOnlyList<TutorialEnemyIdentity> Enemies { get; }
}

internal sealed class TutorialMissionDefinition
{
    public TutorialMissionDefinition(IReadOnlyList<TutorialWaveDefinition> opening,
        IReadOnlyList<TutorialWaveDefinition> reinforcements,
        TutorialWaveDefinition? captain = null)
    {
        Opening = Copy(opening);
        Reinforcements = Copy(reinforcements);
        Captain = captain;
    }

    public IReadOnlyList<TutorialWaveDefinition> Opening { get; }
    public IReadOnlyList<TutorialWaveDefinition> Reinforcements { get; }

    /// <summary>The authored enemy unit captain that closes the attempt, when the stage has one.</summary>
    public TutorialWaveDefinition? Captain { get; }

    private static IReadOnlyList<TutorialWaveDefinition> Copy(IReadOnlyList<TutorialWaveDefinition> waves)
    {
        ArgumentNullException.ThrowIfNull(waves);
        if (waves.Count is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(waves));
        var copy = new TutorialWaveDefinition[waves.Count];
        for (var index = 0; index < copy.Length; index++)
            copy[index] = waves[index] ?? throw new ArgumentException("A wave cannot be null.", nameof(waves));
        return Array.AsReadOnly(copy);
    }
}

internal sealed class TutorialMissionProgress(TutorialMissionDefinition definition, TimeProvider clock)
{
    private static readonly TimeSpan TimeLimit =
        TimeSpan.FromSeconds(TutorialBattleBootstrapCodec.FirstBattleTimeLimitSeconds);
    private readonly TutorialMissionDefinition _definition = definition ?? throw new ArgumentNullException(nameof(definition));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly HashSet<TutorialEnemyIdentity> _remaining = [];
    private long _startedAt;
    private int _waveIndex;

    public TutorialMissionPhase Phase { get; private set; }
    public int Revision { get; private set; }
    public int WaveEpoch { get; private set; }
    public int RemainingEnemyCount => _remaining.Count;
    public ushort DefeatedEnemyCount { get; private set; }
    public ushort PlayerKnockoutCount { get; private set; }
    public bool MusouDemonstrated { get; private set; }
    public TimeSpan? FinishedElapsed { get; private set; }
    public bool IsTerminal => Phase is TutorialMissionPhase.Complete or TutorialMissionPhase.TimedOut;
    public TimeSpan? RemainingTime => Phase == TutorialMissionPhase.NotStarted || IsTerminal ? null :
        (_clock.GetElapsedTime(_startedAt) is var elapsed && elapsed < TimeLimit ? TimeLimit - elapsed : TimeSpan.Zero);
    public TutorialWaveDefinition? CurrentWave { get; private set; }

    public TutorialLesson? CurrentLesson => Phase switch
    {
        TutorialMissionPhase.NormalAttack => TutorialLesson.NormalAttack,
        TutorialMissionPhase.Charge1 => TutorialLesson.Charge1,
        TutorialMissionPhase.Charge2 => TutorialLesson.Charge2,
        TutorialMissionPhase.Charge3 => TutorialLesson.Charge3,
        TutorialMissionPhase.Charge4 => TutorialLesson.Charge4,
        _ => null
    };

    public ushort? ObjectiveText => Phase switch
    {
        TutorialMissionPhase.ApproachRuler => 58,
        TutorialMissionPhase.NormalAttack => 59,
        TutorialMissionPhase.Charge1 => 60,
        TutorialMissionPhase.Charge2 => 61,
        TutorialMissionPhase.Charge3 => 62,
        TutorialMissionPhase.Charge4 => 63,
        TutorialMissionPhase.Reinforcements => 64,
        // 85 is the plain objective-bar wording of the captain, 79 its narration line.
        TutorialMissionPhase.Captain => 85,
        _ => null
    };

    public bool Begin()
    {
        if (Phase != TutorialMissionPhase.NotStarted)
            return false;
        _startedAt = _clock.GetTimestamp();
        Enter(TutorialMissionPhase.ApproachRuler);
        return true;
    }

    public bool ReachedRuler(int observedRevision)
    {
        if (!CanObserve(out _) || observedRevision != Revision ||
            Phase != TutorialMissionPhase.ApproachRuler)
            return false;
        Enter(TutorialMissionPhase.OpeningWaves);
        _waveIndex = 0;
        ActivateWave(_definition.Opening[0]);
        return true;
    }

    public bool EnemyDefeated(int spawnEpoch, TutorialEnemyIdentity enemy, bool creditedToPlayer)
    {
        return CanObserve(out var elapsed) && EnemyDefeatedAt(spawnEpoch, enemy, creditedToPlayer, elapsed);
    }

    // The single-threaded runtime takes this timestamp before changing health, then commits a fatal hit against the same observation.
    internal bool TryAcceptObservation(out TimeSpan elapsed) => CanObserve(out elapsed);

    internal bool EnemyDefeatedAt(int spawnEpoch, TutorialEnemyIdentity enemy,
        bool creditedToPlayer, TimeSpan elapsed)
    {
        if (IsTerminal || elapsed < TimeSpan.Zero || elapsed >= TimeLimit || spawnEpoch != WaveEpoch ||
            Phase is not (TutorialMissionPhase.OpeningWaves or TutorialMissionPhase.Reinforcements
                or TutorialMissionPhase.Captain) ||
            !_remaining.Remove(enemy))
            return false;
        DefeatedEnemyCount++;
        if (creditedToPlayer)
            PlayerKnockoutCount++;
        if (_remaining.Count != 0)
            return true;

        if (Phase == TutorialMissionPhase.Captain)
        {
            CurrentWave = null;
            Finish(TutorialMissionPhase.Complete, elapsed);
            return true;
        }
        var waves = Phase == TutorialMissionPhase.OpeningWaves
            ? _definition.Opening : _definition.Reinforcements;
        if (++_waveIndex < waves.Count)
        {
            ActivateWave(waves[_waveIndex]);
        }
        else if (Phase == TutorialMissionPhase.OpeningWaves)
        {
            CurrentWave = null;
            Enter(TutorialMissionPhase.NormalAttack);
        }
        // testing.progression retail: the captain comes only with 190 player K.O.s and 60 s left at the fall of the last soldier wave
        // (TutorialRetailGrade).
        else if (Legacy.Server.Configuration.ProgressionRules.Retail && !TutorialRetailGrade.CaptainComes(PlayerKnockoutCount, TimeLimit - elapsed))
        {
            CurrentWave = null;
            Finish(TutorialMissionPhase.Complete, elapsed);
        }
        else if (_definition.Captain is { } captain)
        {
            // The last soldier wave is cleared: the captain takes the field alone.
            Enter(TutorialMissionPhase.Captain);
            ActivateWave(captain);
        }
        else
        {
            CurrentWave = null;
            Finish(TutorialMissionPhase.Complete, elapsed);
        }
        return true;
    }

    // Prompt revision prevents an observation queued for an earlier lesson from satisfying a new one.
    public bool DemonstratedLesson(int promptRevision, TutorialLesson lesson)
    {
        if (!CanObserve(out _) || promptRevision != Revision || CurrentLesson != lesson)
            return false;
        Enter(lesson switch
        {
            TutorialLesson.NormalAttack => TutorialMissionPhase.Charge1,
            TutorialLesson.Charge1 => TutorialMissionPhase.Charge2,
            TutorialLesson.Charge2 => TutorialMissionPhase.Charge3,
            TutorialLesson.Charge3 => TutorialMissionPhase.Charge4,
            TutorialLesson.Charge4 => TutorialMissionPhase.Reinforcements,
            _ => throw new InvalidOperationException("Unreachable lesson.")
        });
        if (Phase == TutorialMissionPhase.Reinforcements)
        {
            _waveIndex = 0;
            ActivateWave(_definition.Reinforcements[0]);
        }
        return true;
    }

    public bool DemonstratedMusou(int observedRevision)
    {
        if (!CanObserve(out _) || observedRevision != Revision ||
            Phase != TutorialMissionPhase.Reinforcements || MusouDemonstrated)
            return false;
        MusouDemonstrated = true;
        return true;
    }

    public bool TryExpire()
    {
        if (Phase == TutorialMissionPhase.NotStarted || IsTerminal ||
            _clock.GetElapsedTime(_startedAt) < TimeLimit)
            return false;
        Finish(TutorialMissionPhase.TimedOut, TimeLimit);
        return true;
    }

    private bool CanObserve(out TimeSpan elapsed)
    {
        elapsed = default;
        if (Phase == TutorialMissionPhase.NotStarted || IsTerminal)
            return false;
        elapsed = _clock.GetElapsedTime(_startedAt);
        if (elapsed < TimeLimit)
            return true;
        Finish(TutorialMissionPhase.TimedOut, TimeLimit);
        return false;
    }

    private void ActivateWave(TutorialWaveDefinition wave)
    {
        _remaining.Clear();
        foreach (var enemy in wave.Enemies)
            _remaining.Add(enemy);
        CurrentWave = wave;
        WaveEpoch++;
        Revision++;
    }

    private void Enter(TutorialMissionPhase phase)
    {
        Phase = phase;
        Revision++;
    }

    private void Finish(TutorialMissionPhase phase, TimeSpan elapsed)
    {
        FinishedElapsed = elapsed;
        CurrentWave = null;
        _remaining.Clear();
        Enter(phase);
    }
}
