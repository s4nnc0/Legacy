using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

public enum GearCraftOutcome
{
    Applied,
    UnknownCharacter,
    /// <summary>The piece's saved line is not the one the list was issued with (another connection worked on it meanwhile).</summary>
    Changed,
    NotEnoughItems,
    /// <summary>The character already holds <see cref="GearCraftStore.MaximumLines"/> lines and the attempt would add one.</summary>
    Full,
    /// <summary>
    /// The storage keeps no Loom lines (neither the JSON nor the PostgreSQL storage, nor the persistence layer over one).
    /// </summary>
    Unsupported,
    /// <summary>The attempt costs more gold than the character holds (only an attempt with gold: the Communal Loom).</summary>
    InsufficientGold,
}

/// <summary>The outcome, the piece's line after it (null: the piece keeps its own state) and the economy after it.</summary>
public sealed record GearCraftResult(GearCraftOutcome Outcome, GearCraftLine? Line, CharacterEconomy? Economy);

/// <summary>The Loom's lines of a character's gear pieces (<see cref="GearCraftLine"/>), kept beside the character, not in it.</summary>
internal static class GearCraftStore
{
    /// <summary>The most lines a character holds: four groups of 90 rows.</summary>
    public const int MaximumLines = 4 * Game.ClientGearCatalog.RowsPerGroup;

    public static bool Supports(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.HoldsGearCrafts,
        JsonGameRepository or PostgresGameRepository => true,
        _ => false,
    };

    /// <summary>
    /// A failure every read of the lines raises while it is set (null: none, the server never sets it), as a storage that cannot be read
    /// raises it.
    /// </summary>
    internal static Exception? ReadFault { get; set; }

    /// <summary>The character's lines ordered by catalog id; none when the storage keeps none.</summary>
    public static IReadOnlyList<GearCraftLine> Of(IGameRepository repository, int accountId, int characterId) => ReadFault is { } fault
        ? throw fault
        : repository switch
    {
        PersistenceGateway gateway => gateway.GearCraftsOf(accountId, characterId),
        JsonGameRepository json => json.GearCraftsOf(accountId, characterId),
        PostgresGameRepository postgres => postgres.GearCraftsOf(accountId, characterId),
        _ => [],
    };

    /// <summary>One Loom attempt, all or nothing in one save or transaction.</summary>
    public static GearCraftResult Apply(IGameRepository repository, int accountId, int characterId, DateTimeOffset characterCreatedAt,
        ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken) => repository switch
    {
        PersistenceGateway gateway => gateway.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken),
        JsonGameRepository json => json.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken),
        PostgresGameRepository postgres => postgres.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken),
        _ => new GearCraftResult(GearCraftOutcome.Unsupported, null, null),
    };

    public static GearCraftResult Apply(IGameRepository repository, int accountId, int characterId, DateTimeOffset characterCreatedAt,
        ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, long gold) => repository switch
    {
        PersistenceGateway gateway => gateway.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, gold),
        JsonGameRepository json => json.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, gold),
        PostgresGameRepository postgres => postgres.ApplyGearCraft(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, gold),
        _ => new GearCraftResult(GearCraftOutcome.Unsupported, null, null),
    };

    /// <summary>The gold of an attempt: 0 (the House Loom) or more, never negative (an attempt gives no gold).</summary>
    internal static void CheckGold(long gold) => ArgumentOutOfRangeException.ThrowIfNegative(gold);

    internal static void Check(ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (catalogId == 0 || expected is not null && expected.CatalogId != catalogId || updated is not null && updated.CatalogId != catalogId)
            throw new ArgumentException("A Loom attempt names one gear piece.", nameof(catalogId));
        updated?.Validate();
        if (taken.Any(item => item is null || item.ItemId == 0 || item.Quantity <= 0) ||
            taken.Select(item => item.ItemId).Distinct().Count() != taken.Count)
            throw new ArgumentException("A Loom attempt takes distinct items of positive quantity.", nameof(taken));
    }
}
