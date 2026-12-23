namespace Legacy.Server.Persistence;

/// <summary>What a battle result is the result of.</summary>
public enum BattleResultKind : short
{
    /// <summary>A finished Arena, Melee Confront or Mock Confront battle: its receipt, records and weapon wear.</summary>
    Arena = 1,

    /// <summary>A finished Campaign battle of one character (applied once the result journal exists).</summary>
    Campaign = 2,
}

public sealed record CampaignBattleEntry(int AccountId, int CharacterId, long BattleKey, bool Victory, bool Defeat,
    int Knockouts, int BasesCaptured, int OfficersDefeated, int FlaskUpgrades, int Honor, TimeSpan Elapsed, Guid ProcessId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort Spirit { get; init; }
}

/// <summary>Everything a finished battle leaves in the storage, keyed by <see cref="ResultId"/>.</summary>
public sealed record BattleResult(Guid ResultId, BattleResultKind Kind, DateTimeOffset FinishedAt, ArenaMatchReceipt? Receipt,
    IReadOnlyList<WeaponWearEntry> Wear, CampaignBattleEntry? Campaign = null);

/// <summary>What applying a result did.</summary>
public sealed record BattleResultOutcome(bool Applied, IReadOnlyList<WeaponWearResult> Wear)
{
    /// <summary>What became of a Campaign entry's Spirit, when this call applied one.</summary>
    public SpiritGrant? Spirit { get; init; }
}

/// <summary>
/// A finished battle in one transaction (one save on JSON): the receipt, every participant's record and the weapon wear, all of it or none
/// of it.
/// </summary>
public interface IBattleResultRepository
{
    BattleResultOutcome ApplyBattleResult(BattleResult result, Func<int, int> roll);
}

/// <summary>
/// The result queue of the persistence layer (<c>testing.persistence: queued</c>; only the layer has it, never a storage).
/// </summary>
public interface IBattleResultGateway
{
    void Submit(BattleResult result, Func<int, int> roll, Action<BattleResultOutcome?> onDurable);

    bool Settle(IReadOnlyCollection<int> characterIds, TimeSpan budget);
}

/// <summary>The checks both storages make before a battle result reaches them, the same as their receipt checks.</summary>
internal static class BattleResults
{
    /// <summary>The receipt of an Arena result, after the checks.</summary>
    public static ArenaMatchReceipt ArenaReceiptOf(BattleResult result, Func<int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(roll);
        if (result.Kind != BattleResultKind.Arena || result.Campaign is not null)
            throw new ArgumentException("This server applies Arena results only; a Campaign result needs the result journal.",
                nameof(result));
        var receipt = result.Receipt ?? throw new ArgumentException("An Arena result needs its receipt.", nameof(result));
        if (receipt.MatchId == Guid.Empty || receipt.Participants is not { Count: > 0 } participants ||
            participants.Any(item => item is null) ||
            participants.Select(item => item.CharacterId).Distinct().Count() != participants.Count)
            throw new ArgumentException("An Arena receipt needs an id and distinct participants.", nameof(result));
        if (result.ResultId != receipt.MatchId)
            throw new ArgumentException("An Arena result is keyed by its receipt's match id.", nameof(result));
        if (result.Wear is null || result.Wear.Any(entry => entry is null))
            throw new ArgumentException("A battle result's wear entries cannot be null.", nameof(result));
        return receipt;
    }

    /// <summary>The release of a result the journal holds (<c>testing.persistence: journal</c>).</summary>
    public static readonly BattleResultOutcome Journaled = new(false, Array.Empty<WeaponWearResult>());

    public static (ArenaMatchReceipt? Receipt, CampaignBattleEntry? Campaign) KeyedOf(BattleResult result, Func<int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(roll);
        if (result.Kind == BattleResultKind.Arena)
            return (ArenaReceiptOf(result, roll), null);
        if (result.Kind != BattleResultKind.Campaign || result.Campaign is not { } entry || result.Receipt is not null ||
            result.Wear is not { Count: 0 })
            throw new ArgumentException("A Campaign result needs its entry, and no receipt and no wear.", nameof(result));
        if (entry.CharacterId <= 0 || entry.ProcessId == Guid.Empty ||
            result.ResultId != CampaignResultId(entry.ProcessId, entry.BattleKey, entry.CharacterId))
            throw new ArgumentException("A Campaign result is keyed by its process, battle and character.", nameof(result));
        return (null, entry);
    }

    /// <summary>The key of one character's Campaign battle.</summary>
    public static Guid CampaignResultId(Guid process, long battleKey, int characterId)
    {
        Span<byte> name = stackalloc byte[16 + 8 + 4];
        process.TryWriteBytes(name, bigEndian: true, out _);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(name[16..], battleKey);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(name[24..], characterId);
        Span<byte> hash = stackalloc byte[20];
        System.Security.Cryptography.SHA1.HashData(name, hash);
        hash[6] = (byte)(hash[6] & 0x0F | 0x50);
        hash[8] = (byte)(hash[8] & 0x3F | 0x80);
        return new Guid(hash[..16], bigEndian: true);
    }

    /// <summary>Every character a result names: its participants and the owners of the copies it wears, without repeats.</summary>
    public static IEnumerable<int> CharactersOf(BattleResult? result) =>
        (result?.Receipt?.Participants ?? []).Where(item => item is not null).Select(item => item.CharacterId)
            .Concat((result?.Wear ?? []).Where(entry => entry is not null).Select(entry => entry.CharacterId))
            .Concat(result?.Campaign is { } campaign ? [campaign.CharacterId] : [])
            .Distinct();
}
