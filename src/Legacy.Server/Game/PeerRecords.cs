using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// Where the answers to the record requests for another player's body take that player's character from
/// (<see cref="PeerRecordsTestingRule"/>).
/// </summary>
public static class PeerRecords
{
    private static readonly ConditionalWeakTable<IGameRepository, PeerRecordReader> Readers = new();
    private static PeerRecordsTestingRule _rule = PeerRecordsTestingRule.Direct;

    public static PeerRecordsTestingRule Rule => _rule;

    private static readonly ConditionalWeakTable<IGameRepository, GuardedPeerRecords> Guards = new();
    private static volatile bool _contain;

    /// <summary>How long a character whose read failed is answered as missing without a new read.</summary>
    public static readonly TimeSpan FailureMemory = TimeSpan.FromSeconds(5);

    /// <summary>At most one warning line per character within this time.</summary>
    public static readonly TimeSpan WarningEvery = TimeSpan.FromMinutes(1);

    /// <summary>Characters the failure memory and the warning times keep at most (each).</summary>
    public const int RememberedCharacters = 1024;

    public static FaultContainmentTestingRule FaultRule => _contain ? FaultContainmentTestingRule.Contain : FaultContainmentTestingRule.Off;

    public static void UseFaults(FaultContainmentTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.faultContainment has an unknown value ({(int)rule}).");
        _contain = rule == FaultContainmentTestingRule.Contain;
    }

    public static void Use(PeerRecordsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.peerRecords {rule} is not a rule.");
        _rule = rule;
        // The warmer's thread runs only under CachedWarm: started before the warming is set, stopped after it is cleared.
        var warm = rule == PeerRecordsTestingRule.CachedWarm;
        if (warm)
            CharacterRecordWarmer.Start();
        CharacterRecordCache.Warming = warm;
        if (!warm)
            CharacterRecordWarmer.Stop();
    }

    /// <summary>
    /// Under <see cref="PeerRecordsTestingRule.Direct"/>, and for a storage without a read model (JSON), the repository itself.
    /// </summary>
    public static IGameRepository Reader(IGameRepository repository)
    {
        var reader = _rule is PeerRecordsTestingRule.Cached or PeerRecordsTestingRule.CachedWarm && repository is ICharacterRecordCache
            ? Readers.GetValue(repository, static inner => new PeerRecordReader(inner))
            : repository;
        return _contain ? Guards.GetValue(reader, static inner => new GuardedPeerRecords(inner)) : reader;
    }
}

/// <summary>The peer record reads under faultContainment contain.</summary>
internal sealed class GuardedPeerRecords(IGameRepository inner) : IGameRepository
{
    private readonly ConcurrentDictionary<int, long> _failedUntil = new();
    private readonly ConcurrentDictionary<int, long> _warnedAt = new();
    private readonly ConcurrentDictionary<int, Character> _lastRead = new();
    private long _failures, _remembered, _servedLast;
    private int _lastCount;

    /// <summary>The clock in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>The lines of failed reads, across every storage.</summary>
    internal static readonly FaultLineBudget FaultLines = new(10, TimeSpan.FromSeconds(10));

    public IGameRepository Inner => inner;

    /// <summary>Reads that threw.</summary>
    internal long Failures => Interlocked.Read(ref _failures);

    /// <summary>Requests answered from the failure memory, without a read.</summary>
    internal long Remembered => Interlocked.Read(ref _remembered);

    /// <summary>Requests answered from a character's last good read because its read failed or is remembered as failed.</summary>
    internal long ServedLast => Interlocked.Read(ref _servedLast);

    /// <summary>The entries of the three maps.</summary>
    internal (int Failed, int Warned, int Last) MapSizes => (_failedUntil.Count, _warnedAt.Count, _lastRead.Count);

    public Character? GetCharacter(int accountId, int characterId)
    {
        var now = Clock();
        if (_failedUntil.TryGetValue(characterId, out var until) && now < until)
        {
            Interlocked.Increment(ref _remembered);
            return LastGood(accountId, characterId);
        }
        try
        {
            var character = inner.GetCharacter(accountId, characterId);
            if (character is null)
                ForgetLast(characterId);
            else
                KeepLast(characterId, character);
            return character;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            Interlocked.Increment(ref _failures);
            Keep(_failedUntil, characterId, now + (long)PeerRecords.FailureMemory.TotalMilliseconds, now);
            var last = LastGood(accountId, characterId);
            if (!_warnedAt.TryGetValue(characterId, out var warned) || now - warned >= (long)PeerRecords.WarningEvery.TotalMilliseconds)
            {
                Keep(_warnedAt, characterId, now, now - (long)PeerRecords.WarningEvery.TotalMilliseconds);
                if (FaultLines.Admit($"Peer record of character {characterId} could not be read ({Battle.ArenaMatch.Describe(exception)}); " +
                        (last is null ? "answered as a missing one" : "answered from its last good read") +
                        $" and not read again for {PeerRecords.FailureMemory.TotalSeconds:0} s " +
                        $"({Interlocked.Read(ref _failures)} failed read(s) of this storage, faultContainment).") is { } line)
                    // Not on this thread: a room push may read its members under the room's lock.
                    ThreadPool.UnsafeQueueUserWorkItem(static line => LastChance.GuardedLine(false, line), line, preferLocal: false);
            }
            return last;
        }
    }

    /// <summary>The character's last good read when it belongs to the account asked for, else null.</summary>
    private Character? LastGood(int accountId, int characterId)
    {
        if (!_lastRead.TryGetValue(characterId, out var last) || last.AccountId != accountId)
            return null;
        Interlocked.Increment(ref _servedLast);
        return last;
    }

    /// <summary>
    /// Keeps a good read; at <see cref="PeerRecords.RememberedCharacters"/> characters one other character's read goes first (any one: the
    /// map only spares an outage the failure answer).
    /// </summary>
    private void KeepLast(int characterId, Character character)
    {
        if (_lastRead.ContainsKey(characterId))
        {
            _lastRead[characterId] = character;
            return;
        }
        // The count is kept here: ConcurrentDictionary.Count takes every lock of the map, and this runs for every good read.
        if (Volatile.Read(ref _lastCount) >= PeerRecords.RememberedCharacters)
            foreach (var (key, _) in _lastRead)
            {
                ForgetLast(key);
                if (Volatile.Read(ref _lastCount) < PeerRecords.RememberedCharacters)
                    break;
            }
        if (_lastRead.TryAdd(characterId, character))
            Interlocked.Increment(ref _lastCount);
        else
            _lastRead[characterId] = character;
    }

    private void ForgetLast(int characterId)
    {
        if (_lastRead.TryRemove(characterId, out _))
            Interlocked.Decrement(ref _lastCount);
    }

    /// <summary>Keeps a time for a character.</summary>
    private static void Keep(ConcurrentDictionary<int, long> times, int characterId, long value, long stale)
    {
        if (times.Count >= PeerRecords.RememberedCharacters && !times.ContainsKey(characterId))
        {
            foreach (var (key, time) in times)
                if (time <= stale)
                    times.TryRemove(new KeyValuePair<int, long>(key, time));
            if (times.Count >= PeerRecords.RememberedCharacters)
                return;
        }
        times[characterId] = value;
    }

    public Account? Authenticate(string username, string password) => inner.Authenticate(username, password);

    public Account CreateAccount(string username, string password) => inner.CreateAccount(username, password);

    public bool SetEulaAccepted(int accountId) => inner.SetEulaAccepted(accountId);

    public IReadOnlyList<Character> GetCharacters(int accountId) => inner.GetCharacters(accountId);

    public bool IsCharacterOwnedBy(int accountId, int characterId) => inner.IsCharacterOwnedBy(accountId, characterId);

    public Character? EnsureCharacterHasWeapon(int accountId, int characterId, ushort weaponCatalogId, byte catalogRank) =>
        inner.EnsureCharacterHasWeapon(accountId, characterId, weaponCatalogId, catalogRank);

    public Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId) =>
        inner.EquipOwnedWeapon(accountId, characterId, weaponInstanceId);

    public Character? UpdateCharacterEquipment(int accountId, int characterId, IReadOnlyList<ushort> equipmentIds) =>
        inner.UpdateCharacterEquipment(accountId, characterId, equipmentIds);

    public Character? UpdateHouseFurniture(int accountId, int characterId, IReadOnlyList<HouseFurnitureItem> items) =>
        inner.UpdateHouseFurniture(accountId, characterId, items);

    public Character? MarkFirstBattleCompleted(int accountId, int characterId) =>
        inner.MarkFirstBattleCompleted(accountId, characterId);

    public bool IsCharacterNameAvailable(string name) => inner.IsCharacterNameAvailable(name);

    public Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        inner.CreateCharacter(accountId, appearance, maximumCharacters);

    public bool DeleteCharacter(int accountId, int characterId) => inner.DeleteCharacter(accountId, characterId);
}

/// <summary>A storage whose GetCharacter answers from its read model; the other thirteen calls go to the storage.</summary>
internal sealed class PeerRecordReader(IGameRepository inner) : IGameRepository
{
    private readonly ICharacterRecordCache _records = (ICharacterRecordCache)inner;

    public IGameRepository Inner => inner;

    public Character? GetCharacter(int accountId, int characterId) => _records.GetCachedCharacter(accountId, characterId);

    public Account? Authenticate(string username, string password) => inner.Authenticate(username, password);

    public Account CreateAccount(string username, string password) => inner.CreateAccount(username, password);

    public bool SetEulaAccepted(int accountId) => inner.SetEulaAccepted(accountId);

    public IReadOnlyList<Character> GetCharacters(int accountId) => inner.GetCharacters(accountId);

    public bool IsCharacterOwnedBy(int accountId, int characterId) => inner.IsCharacterOwnedBy(accountId, characterId);

    public Character? EnsureCharacterHasWeapon(int accountId, int characterId, ushort weaponCatalogId, byte catalogRank) =>
        inner.EnsureCharacterHasWeapon(accountId, characterId, weaponCatalogId, catalogRank);

    public Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId) =>
        inner.EquipOwnedWeapon(accountId, characterId, weaponInstanceId);

    public Character? UpdateCharacterEquipment(int accountId, int characterId, IReadOnlyList<ushort> equipmentIds) =>
        inner.UpdateCharacterEquipment(accountId, characterId, equipmentIds);

    public Character? UpdateHouseFurniture(int accountId, int characterId, IReadOnlyList<HouseFurnitureItem> items) =>
        inner.UpdateHouseFurniture(accountId, characterId, items);

    public Character? MarkFirstBattleCompleted(int accountId, int characterId) =>
        inner.MarkFirstBattleCompleted(accountId, characterId);

    public bool IsCharacterNameAvailable(string name) => inner.IsCharacterNameAvailable(name);

    public Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        inner.CreateCharacter(accountId, appearance, maximumCharacters);

    public bool DeleteCharacter(int accountId, int characterId) => inner.DeleteCharacter(accountId, characterId);
}
