using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>The dyes in the Merchant's stock (<see cref="LoomDyesTestingRule"/>).</summary>
public static class LoomDyes
{
    /// <summary>The tier of all three dye offers (table 6 field 7 = 2).</summary>
    public const byte DyeTier = 2;

    private static LoomDyesTestingRule _rule = LoomDyesTestingRule.Off;

    private static readonly IReadOnlyList<CityMarketCatalog.Offer> Dyes =
    [
        new(LoomDyeRules.PowderedDye, "Powdered Dye", DyeTier),
        new(LoomDyeRules.LiquidDye, "Liquid Dye", DyeTier),
        new(LoomDyeRules.ConcentratedDye, "Concentrated Dye", DyeTier),
    ];

    /// <summary>The Merchant's stock with the three dyes, in item order.</summary>
    public static IReadOnlyList<CityMarketCatalog.Offer> Merchant { get; } =
        [.. CityMarketCatalog.Merchant.Concat(Dyes).OrderBy(offer => offer.ItemId)];

    public static LoomDyesTestingRule Rule => _rule;

    /// <summary>The Merchant sells the dyes (testing.loomDyes merchant).</summary>
    public static bool Active => _rule != LoomDyesTestingRule.Off;

    public static void Use(LoomDyesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.loomDyes must be off or merchant.");
        _rule = rule;
    }

    /// <summary>The start line of testing.loomDyes.</summary>
    public static string StartLine(LoomDyesTestingRule rule) =>
        $"Loom dyes: {rule} (" + (rule == LoomDyesTestingRule.Off
            ? "no shop sells a dye"
            : $"the Merchant's Purchase lists Powdered Dye ({LoomDyeRules.PowderedDye}), Liquid Dye ({LoomDyeRules.LiquidDye}) and Concentrated Dye " +
              $"({LoomDyeRules.ConcentratedDye}) at {Dyes[0].UnitPrice} gold each, {Merchant.Count} items in all, and buys them back for {Dyes[0].SellPrice}") + ").";

    /// <summary>A dye of the Merchant's stock under the rule (the other items are <see cref="CityMarketCatalog.Merchant"/>'s).</summary>
    public static bool TryFind(ushort itemId, out CityMarketCatalog.Offer offer)
    {
        offer = Dyes.FirstOrDefault(candidate => candidate.ItemId == itemId)!;
        return offer is not null;
    }
}
