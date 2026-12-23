namespace Legacy.Server.Persistence;

/// <summary>One saved weapon copy a finished battle wears (<see cref="Game.WeaponWear"/>).</summary>
public sealed record WeaponWearEntry(int AccountId, int CharacterId, int WeaponInstanceId, int Level, int Players, ushort Support = 0);

/// <summary>What one entry did: the copy's notes for the log, or why it was left.</summary>
public sealed record WeaponWearResult(WeaponWearEntry Entry, bool Worn, string Note);

public interface IWeaponWearRepository
{
    /// <summary>Wears every listed copy the character still owns, all in one save; a copy that is gone is left out.</summary>
    IReadOnlyList<WeaponWearResult> WearWeapons(IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll);
}
