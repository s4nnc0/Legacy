namespace Legacy.Server.Persistence;

/// <summary>The battles of one character in one PvP kind (by battle mode: 16 Arena, 1 Melee Confront, 0 Mock Confront).</summary>
public sealed record ArenaRecord(
    int AccountId,
    int CharacterId,
    DateTimeOffset CharacterCreatedAt,
    byte Mode,
    int Matches,
    int Victories,
    int Defeats,
    int Draws,
    int Knockouts,
    int Withdrawals,
    int Honor,
    int PlaySeconds)
{
    /// <summary>All K.O.s (troops and players) over every battle of the kind.</summary>
    public int TotalKnockouts { get; init; }

    /// <summary>Bases taken (Results "Occupy") over every battle of the kind.</summary>
    public int Occupied { get; init; }

    /// <summary>Flask upgrades used over every battle of the kind.</summary>
    public int Upgrades { get; init; }
}

/// <summary>One player's part of a finished Arena battle.</summary>
public sealed record ArenaMatchParticipant(int AccountId, int CharacterId, int Team, bool Victory, bool Defeat,
    int Knockouts, int Withdrawals, int Honor)
{
    /// <summary>All K.O.s of the battle (troops and players); <see cref="Knockouts"/> counts the commanders.</summary>
    public int? TotalKnockouts { get; init; }

    public int? Occupied { get; init; }

    public int? Upgrades { get; init; }
}

/// <summary>A finished Arena battle, kept by its id so that the same battle is never counted twice.</summary>
public sealed record ArenaMatchReceipt(Guid MatchId, byte Mode, DateTimeOffset FinishedAt, int ElapsedSeconds, byte Code,
    int FirstTeamKnockouts, int SecondTeamKnockouts, IReadOnlyList<ArenaMatchParticipant> Participants);

public interface IArenaRecordRepository
{
    ArenaRecord? GetArenaRecord(int accountId, int characterId, byte mode = 16);

    bool HasArenaReceipt(Guid matchId);

    /// <summary>
    /// Adds a finished battle to every participant's record and keeps its receipt, in one save: either all of it is written or nothing is.
    /// </summary>
    bool RecordArenaMatch(ArenaMatchReceipt receipt);
}
