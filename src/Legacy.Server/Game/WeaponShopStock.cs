using Legacy.Server.Battle;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class WeaponShopStock
{
    public const int MaximumLines = 72;
    public const int MaximumResults = 100;
    public const uint AllLines = 0xFF;
    public const uint ListingBase = 0x0001_0000;
    public const uint BuyPricePerLevel = 1000;
    public const uint SellPricePerLevel = 250;

    /// <summary>A line of the stock: family and variant (table 4 bytes +2, +3) and the offered rows, rank 1 first.</summary>
    public sealed record Line(byte Family, byte Variant, ushort FlagId, IReadOnlyList<ClientWeaponDefinition> Rows);

    /// <summary>One offered row of a search: the listing id, the row and its price.</summary>
    public sealed record Offer(uint Listing, ClientWeaponDefinition Definition, uint Price);

    /// <summary>The price of a weapon of <paramref name="rank"/> (0..5): 1000 gold a level.</summary>
    public static uint BuyPrice(byte rank) => BuyPricePerLevel * (uint)(rank + 1);

    /// <summary>What the Merchant pays for a weapon of <paramref name="rank"/>: 250 gold a level.</summary>
    public static uint SellPrice(byte rank) => SellPricePerLevel * (uint)(rank + 1);

    public static uint ListingOf(ushort catalogId) => ListingBase + catalogId;

    /// <summary>The lines offered to <paramref name="character"/>, in numerical weapon order.</summary>
    public static IReadOnlyList<Line> LinesFor(Character character, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapons);
        var arsenal = TestingArsenal.Current;
        var unreleased = arsenal.Applies(character);
        var candidates = arsenal.Policy.IsOff
            ? CatalogLines(weapons)
            : arsenal.Policy.Lines.Select(line => (Family: line.Family, Variant: line.Variant, Ids: (IReadOnlyList<ushort>)line.Ids));
        var lines = new List<Line>();
        foreach (var (family, variant, ids) in candidates)
        {
            // Hide the two imported lines only from Blacksmith stock.
            if ((family == 32 && variant == 1) || (family == 33 && variant == 0))
                continue;
            var rows = new List<ClientWeaponDefinition>();
            foreach (var id in ids)
            {
                if (id == 0 || !ParticipantLoadout.IsPlayerWeapon(id) || !weapons.TryGet(id, out var definition))
                    continue;
                if (definition.IsReleased || unreleased && arsenal.Policy.Allows(id))
                    rows.Add(definition);
            }
            if (rows.Count == 0)
                continue;
            var first = WeaponLine.IdOf(family, variant, 0);
            var flag = weapons.TryGet(first, out var head) && head.Rank == 0 && (head.ModelFamily & 0xFF) == family &&
                head.ModelFamily >> 8 == variant ? first : (ushort)0;
            lines.Add(new Line(family, variant, flag, rows));
            if (lines.Count == MaximumLines)
                break;
        }
        return InDisplayOrder(lines);
    }

    // Sort the offered lines independently of persistent catalog IDs and instance IDs.
    internal static IReadOnlyList<Line> InDisplayOrder(IEnumerable<Line> lines) =>
        lines.OrderBy(line => (line.Family, line.Variant) switch
        {
            (1, 1) => 71,
            (26, 1) => 201,
            (32, 0) => 199,
            (32, 1) => 209,
            (33, 0) => 402,
            (33, 1) => 366,
            (34, 0) => 171,
            (34, 1) => 205,
            _ => 69 + (line.Family - 1) * 4 + line.Variant * 2
        }).ThenBy(line => line.Family).ThenBy(line => line.Variant).ToArray();

    /// <summary>Without a policy: the rows of table 4 that name their family, variant and rank, of every player weapon line.</summary>
    private static IEnumerable<(byte Family, byte Variant, IReadOnlyList<ushort> Ids)> CatalogLines(ClientWeaponCatalog weapons)
    {
        for (var family = 1; family <= 34; family++)
            for (var variant = 0; variant <= 1; variant++)
            {
                var ids = new ushort[WeaponLine.Ranks];
                for (var rank = 0; rank < WeaponLine.Ranks; rank++)
                {
                    var id = WeaponLine.IdOf(family, variant, rank);
                    if (weapons.TryGet(id, out var definition) && (definition.ModelFamily & 0xFF) == family &&
                        definition.ModelFamily >> 8 == variant && definition.Rank == rank)
                        ids[rank] = id;
                }
                yield return ((byte)family, (byte)variant, ids);
            }
    }

    /// <summary>The 0x1B1 flags of the panel's opening: the rank-1 id of every line.</summary>
    public static byte[] Flags(IReadOnlyList<Line> lines)
    {
        var flags = new byte[CityMarketWindowWireCodec.BrokerWeaponFilterLength];
        foreach (var line in lines.Take(MaximumLines))
            if (line.FlagId != 0 && line.FlagId < flags.Length)
                flags[line.FlagId] = 1;
        return flags;
    }

    /// <summary>The rows a search gives, at most <see cref="MaximumResults"/>.</summary>
    public static IReadOnlyList<Offer> Search(IReadOnlyList<Line> lines, uint key, byte variant, byte minimumIndex, byte maximumIndex,
        uint maximumPrice)
    {
        var lowest = minimumIndex + 1;
        var highest = maximumIndex >= 5 ? 6 : maximumIndex + 1;
        return lines
            .Where(line => key == AllLines || line.Family == key && line.Variant == variant)
            .SelectMany(line => line.Rows)
            .Where(row => row.Rank + 1 >= lowest && row.Rank + 1 <= highest && BuyPrice(row.Rank) <= maximumPrice)
            .Take(MaximumResults)
            .Select(row => new Offer(ListingOf(row.CatalogId), row, BuyPrice(row.Rank)))
            .ToArray();
    }

    /// <summary>The offered row of a listing id, or null.</summary>
    public static ClientWeaponDefinition? Find(IReadOnlyList<Line> lines, uint listing) =>
        listing <= ListingBase || listing - ListingBase > ushort.MaxValue ? null :
        lines.SelectMany(line => line.Rows).FirstOrDefault(row => row.CatalogId == listing - ListingBase);
}
