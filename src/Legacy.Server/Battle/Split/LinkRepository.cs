using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>The Battle process's storage: none.</summary>
public sealed partial class LinkRepository : IGameRepository, IBattleResultRepository, IBattleResultGateway
{
    private static long _calls;
    private long _mine;
    private long _snapshotReads;
    private Func<int, int, Character?>? _snapshot;

    /// <summary>Calls on this one.</summary>
    public long MyCalls => Interlocked.Read(ref _mine);

    /// <summary>Characters answered from the matches of this process.</summary>
    public long SnapshotReads => Interlocked.Read(ref _snapshotReads);

    /// <summary>Where <see cref="GetCharacter"/> finds a seat's frozen character (set once by the match link).</summary>
    internal void UseSnapshot(Func<int, int, Character?> snapshot) => _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));

    public Account? Authenticate(string username, string password) => throw Refused(nameof(Authenticate));
    public Account CreateAccount(string username, string password) => throw Refused(nameof(CreateAccount));
    public bool SetEulaAccepted(int accountId) => throw Refused(nameof(SetEulaAccepted));
    public IReadOnlyList<Character> GetCharacters(int accountId) => throw Refused(nameof(GetCharacters));

    public Character? GetCharacter(int accountId, int characterId) =>
        Snapshot(accountId, characterId) ?? throw Refused(nameof(GetCharacter));

    public bool IsCharacterOwnedBy(int accountId, int characterId) =>
        Snapshot(accountId, characterId) is not null ? true : throw Refused(nameof(IsCharacterOwnedBy));

    public Character? EnsureCharacterHasWeapon(int accountId, int characterId, ushort weaponCatalogId, byte catalogRank) =>
        throw Refused(nameof(EnsureCharacterHasWeapon));

    public Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId) => throw Refused(nameof(EquipOwnedWeapon));

    public Character? UpdateCharacterEquipment(int accountId, int characterId, IReadOnlyList<ushort> equipmentIds) =>
        throw Refused(nameof(UpdateCharacterEquipment));

    public Character? UpdateHouseFurniture(int accountId, int characterId, IReadOnlyList<HouseFurnitureItem> items) =>
        throw Refused(nameof(UpdateHouseFurniture));

    public Character? MarkFirstBattleCompleted(int accountId, int characterId) => throw Refused(nameof(MarkFirstBattleCompleted));
    public bool IsCharacterNameAvailable(string name) => throw Refused(nameof(IsCharacterNameAvailable));
    public Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters) => throw Refused(nameof(CreateCharacter));
    public bool DeleteCharacter(int accountId, int characterId) => throw Refused(nameof(DeleteCharacter));

    /// <summary>Never applied here: the result goes to the town over the link.</summary>
    public BattleResultOutcome ApplyBattleResult(BattleResult result, Func<int, int> roll) => throw Refused(nameof(ApplyBattleResult));

    /// <summary>Never handed over here: the result goes to the town over the link.</summary>
    public void Submit(BattleResult result, Func<int, int> roll, Action<BattleResultOutcome?> onDurable) => throw Refused(nameof(Submit));

    /// <summary>Nothing of this process waits in a storage's barrier.</summary>
    public bool Settle(IReadOnlyCollection<int> characterIds, TimeSpan budget) => true;

    /// <summary>
    /// A Campaign battle's own character first (the town's copy in CreateSolo: its saved weapon, Musou profile and flask ring), then the
    /// frozen character of an Arena seat.
    /// </summary>
    private Character? Snapshot(int accountId, int characterId)
    {
        if (accountId <= 0 || characterId <= 0 ||
            (SoloSnapshot(accountId, characterId) ?? _snapshot?.Invoke(accountId, characterId)) is not { } character)
            return null;
        Interlocked.Increment(ref _snapshotReads);
        return character;
    }

    private InvalidOperationException Refused(string call)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _mine);
        return new InvalidOperationException($"The Battle process has no storage: {call} is not served there.");
    }
}
