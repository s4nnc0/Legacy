using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Packets of the Antiques Dealer's Items and Gems panels.</summary>
public static class CityAntiquesWireCodec
{
    public const ushort PurchaseResult = 0x032A;

    public const int StackLimit = unchecked((int)0xFFFF091A);
    public const int InsufficientLegacyPoints = unchecked((int)0xFFFF091C);
    public const int InventoryChanged = unchecked((int)0xFFFF091B);
    public const int Failure = -1;

    public const int MaximumCatalogRows = 1000;

    /// <summary>0A0B: sequence, result 0, task.</summary>
    public static byte[] BuildCatalog(int sequence, ushort task, CharacterEconomy economy,
        IReadOnlyList<CityAntiquesCatalog.Offer> offers)
    {
        ArgumentNullException.ThrowIfNull(economy);
        ArgumentNullException.ThrowIfNull(offers);
        if (task is not (CityAntiquesCatalog.ItemsTask or CityAntiquesCatalog.GemsTask))
            throw new ArgumentOutOfRangeException(nameof(task));
        if (offers.Count is 0 or > MaximumCatalogRows) throw new ArgumentOutOfRangeException(nameof(offers));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt32(WirePoints(economy.LegacyPoints));
        writer.WriteByte((byte)Math.Min(economy.OccupiedItemTypes, byte.MaxValue));
        // testing.progression retail: the item types of the new House, 30.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) writer.WriteByte(Legacy.Server.Game.Scenario.RetailHouse.ItemTypes); else
        writer.WriteByte(CityMarketCatalog.ItemTypeCapacity);
        if (ItemStacks.Active) writer.WriteByte(ItemStacks.WireMaximum); else
        writer.WriteByte(CityMarketCatalog.StackMaximum);
        writer.WriteUInt16((ushort)offers.Count);
        foreach (var offer in offers)
        {
            writer.WriteUInt16(offer.ItemId);
            writer.WriteUInt32(offer.Price);
            writer.WriteByte((byte)Math.Min(economy.QuantityOf(offer.ItemId), byte.MaxValue));
        }
        return writer.ToArray();
    }

    /// <summary>032A: u32 sequence, i32 result, u32 Legacy Points.</summary>
    public static byte[] BuildPurchaseResult(int sequence, int result, long legacyPoints)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PurchaseResult);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt32(WirePoints(legacyPoints));
        return writer.ToArray();
    }

    private static uint WirePoints(long points) => (uint)Math.Clamp(points, 0, int.MaxValue);
}
