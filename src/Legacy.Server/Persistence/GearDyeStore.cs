using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of a dye attempt: <see cref="GearCraftResult"/> and whether the granted item was given.</summary>
public sealed record GearDyeResult(GearCraftOutcome Outcome, GearCraftLine? Line, CharacterEconomy? Economy, bool Granted);

/// <summary>One saved colour of a character's gear piece (a Loom line whose colour is not 0).</summary>
public sealed record GearColourLine(int CharacterId, DateTimeOffset CharacterCreatedAt, ushort CatalogId, byte Colour);

internal static class GearDyeStore
{
    /// <summary>The most of a granted item a character holds: the client's u8 count (as Ore's 255).</summary>
    public const int GrantMaximum = byte.MaxValue;

    /// <summary>The item types a character holds at most (the Sell Items catalog's 110 slots).</summary>
    public const int ItemTypeCapacity = Game.CityMarketCatalog.ItemTypeCapacity;

    /// <summary>
    /// A failure every dye save raises while it is set (null: none, the server never sets it), as a storage that cannot be written raises
    /// it.
    /// </summary>
    internal static Exception? SaveFault { get; set; }

    public static GearDyeResult Apply(IGameRepository repository, int accountId, int characterId, DateTimeOffset characterCreatedAt,
        ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant) => SaveFault is { } fault
        ? throw fault
        : repository switch
    {
        PersistenceGateway gateway => gateway.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant),
        JsonGameRepository json => json.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant),
        PostgresGameRepository postgres => postgres.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant),
        _ => new GearDyeResult(GearCraftOutcome.Unsupported, null, null, false),
    };

    public static GearDyeResult Apply(IGameRepository repository, int accountId, int characterId, DateTimeOffset characterCreatedAt,
        ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant, long gold) => SaveFault is { } fault
        ? throw fault
        : repository switch
    {
        PersistenceGateway gateway => gateway.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant, gold),
        JsonGameRepository json => json.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant, gold),
        PostgresGameRepository postgres => postgres.ApplyGearDye(accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant, gold),
        _ => new GearDyeResult(GearCraftOutcome.Unsupported, null, null, false),
    };

    /// <summary>
    /// Every saved colour of the storage, ordered by character and catalog id; none when the storage keeps no Loom lines.
    /// </summary>
    public static IReadOnlyList<GearColourLine> Colours(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.GearColours(),
        JsonGameRepository json => json.GearColours(),
        PostgresGameRepository postgres => postgres.GearColours(),
        _ => [],
    };

    /// <summary>The items after the attempt.</summary>
    internal static Dictionary<ushort, int> ItemsAfter(CharacterEconomy economy, IReadOnlyList<ItemStack> taken, ushort grant, out bool granted)
    {
        ArgumentNullException.ThrowIfNull(economy);
        ArgumentNullException.ThrowIfNull(taken);
        var items = new Dictionary<ushort, int>();
        foreach (var item in economy.Items)
            items[item.ItemId] = items.GetValueOrDefault(item.ItemId) + item.Quantity;
        foreach (var used in taken)
            items[used.ItemId] = items.GetValueOrDefault(used.ItemId) - used.Quantity;
        granted = false;
        if (grant != 0)
        {
            var held = Math.Max(0, items.GetValueOrDefault(grant));
            var types = items.Count(item => item.Value > 0);
            if (held < GrantMaximum && (held > 0 || types < ItemTypeCapacity))
            {
                items[grant] = held + 1;
                granted = true;
            }
        }
        return items;
    }

    internal static void Check(ushort catalogId, GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant)
    {
        GearCraftStore.Check(catalogId, expected, updated, taken);
        if (grant != 0 && taken.Any(item => item.ItemId == grant))
            throw new ArgumentException("A dye attempt does not take the item it may give.", nameof(grant));
    }
}
