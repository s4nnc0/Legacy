namespace Legacy.Server.Domain;

public enum TutorialAttemptOutcome : byte
{
    Victory = 1,
    TimedOut = 2
}

/// <summary>Immutable, server-authored result of one accepted tutorial attempt.</summary>
public sealed record TutorialAttemptResult
{
    public TutorialAttemptResult(
        Guid attemptId,
        int accountId,
        int characterId,
        long battleGeneration,
        long sourceConnectionId,
        TutorialAttemptOutcome outcome,
        TimeSpan elapsed,
        ushort knockoutCount,
        ushort evaluation)
    {
        if (attemptId == Guid.Empty) throw new ArgumentException("Attempt identity is required.", nameof(attemptId));
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        if (characterId <= 0) throw new ArgumentOutOfRangeException(nameof(characterId));
        if (battleGeneration <= 0) throw new ArgumentOutOfRangeException(nameof(battleGeneration));
        if (sourceConnectionId <= 0) throw new ArgumentOutOfRangeException(nameof(sourceConnectionId));
        if (outcome is not (TutorialAttemptOutcome.Victory or TutorialAttemptOutcome.TimedOut))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        if (outcome == TutorialAttemptOutcome.TimedOut && evaluation != 0)
            throw new ArgumentException("A timed-out attempt cannot carry a successful evaluation.", nameof(evaluation));
        AttemptId = attemptId;
        AccountId = accountId;
        CharacterId = characterId;
        BattleGeneration = battleGeneration;
        SourceConnectionId = sourceConnectionId;
        Outcome = outcome;
        Elapsed = elapsed;
        KnockoutCount = knockoutCount;
        Evaluation = evaluation;
    }

    public Guid AttemptId { get; }
    public int AccountId { get; }
    public int CharacterId { get; }
    public long BattleGeneration { get; }
    public long SourceConnectionId { get; }
    public TutorialAttemptOutcome Outcome { get; }
    public TimeSpan Elapsed { get; }
    public ushort KnockoutCount { get; }

    public ushort Evaluation { get; }
}
