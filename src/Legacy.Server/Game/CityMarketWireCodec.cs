using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Packets of the Merchant Purchase panel and Sell Items panel.</summary>
public static class CityMarketWireCodec
{
    public const ushort PurchaseResult = 0x0317;
    public const ushort SaleResult = 0x0318;

    public const int SellItemSlots = 110;

    public const int InsufficientGold = unchecked((int)0xFFFF09E4);
    public const int StackLimit = unchecked((int)0xFFFF09DF);
    public const int InventoryChanged = unchecked((int)0xFFFF09E3);
    public const int NotEnoughItems = unchecked((int)0xFFFF09E2);
    public const int Failure = -1;

    public const int MaximumPurchaseRows = 681;

    /// <summary>0A0B: sequence, result 0, task.</summary>
    public static byte[] BuildCatalog(int sequence, CharacterEconomy economy, IReadOnlyList<CityMarketCatalog.Offer> offers)
    {
        ArgumentNullException.ThrowIfNull(economy);
        ArgumentNullException.ThrowIfNull(offers);
        if (offers.Count is 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(offers));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(CityMarketCatalog.PurchaseTask);
        writer.WriteUInt32(WireGold(economy.Gold));
        writer.WriteByte((byte)Math.Min(economy.OccupiedItemTypes, byte.MaxValue));
        // testing.progression retail: the item types of the new House, 30.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) writer.WriteByte(Legacy.Server.Game.Scenario.RetailHouse.ItemTypes); else
        writer.WriteByte(CityMarketCatalog.ItemTypeCapacity);
        writer.WriteByte(CityMarketCatalog.StackMaximum);
        // The stack byte just written: the rule's maximum in place of 5.
        if (ItemStacks.Active) writer = ItemStacks.WithStackAt(writer, ItemStacks.CatalogStackAt);
        writer.WriteUInt16((ushort)offers.Count);
        foreach (var offer in offers)
        {
            writer.WriteUInt16(offer.ItemId);
            writer.WriteUInt32(offer.UnitPrice);
            writer.WriteByte((byte)Math.Min(economy.QuantityOf(offer.ItemId), byte.MaxValue));
        }
        return writer.ToArray();
    }

    public enum PurchaseParse { NotPurchase, Malformed, Parsed }

    public sealed record PurchaseRequest(int Sequence, byte Mode, int Target, IReadOnlyList<(ushort ItemId, byte Quantity)> Rows);

    public static PurchaseParse TryParsePurchase(ReadOnlySpan<byte> packet, out PurchaseRequest? request) =>
        TryParseRows(packet, CityMarketCatalog.PurchaseTask, out request);

    public static PurchaseParse TryParseSale(ReadOnlySpan<byte> packet, out PurchaseRequest? request) =>
        TryParseRows(packet, CityMarketCatalog.SellItemsTask, out request);

    /// <summary>
    /// The shared 0A03 row list of the item panels: u32 sequence, u16 task, u8 mode, u32 target, u16 payload length, u32 row count and per
    /// row u16 item id and u8 quantity.
    /// </summary>
    public static PurchaseParse TryParseRows(ReadOnlySpan<byte> packet, ushort task, out PurchaseRequest? request)
    {
        request = null;
        if (packet.Length < 9 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != task)
            return PurchaseParse.NotPurchase;
        if (packet.Length < 19) return PurchaseParse.Malformed;
        var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var count = BinaryPrimitives.ReadUInt32BigEndian(packet[15..]);
        if (payloadLength != packet.Length - 15 || count is 0 or > MaximumPurchaseRows || payloadLength != 4 + 3 * count)
            return PurchaseParse.Malformed;
        var rows = new (ushort, byte)[count];
        for (var i = 0; i < count; i++)
            rows[i] = (BinaryPrimitives.ReadUInt16BigEndian(packet[(19 + 3 * i)..]), packet[21 + 3 * i]);
        request = new(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]), rows);
        return PurchaseParse.Parsed;
    }

    /// <summary>0317: u32 sequence, i32 result, u32 gold.</summary>
    public static byte[] BuildPurchaseResult(int sequence, int result, long gold)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PurchaseResult);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt32(WireGold(gold));
        return writer.ToArray();
    }

    /// <summary>0A0B task 117: sequence, result 0, task.</summary>
    public static byte[] BuildSellCatalog(int sequence, CharacterEconomy economy, Func<ushort, uint?> sellPriceOf)
    {
        ArgumentNullException.ThrowIfNull(economy);
        ArgumentNullException.ThrowIfNull(sellPriceOf);
        var slots = economy.Items
            .Where(item => item.Quantity > 0 && sellPriceOf(item.ItemId) is not null)
            .OrderBy(item => item.ItemId)
            .Take(SellItemSlots)
            .ToArray();
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(CityMarketCatalog.SellItemsTask);
        writer.WriteUInt32(WireGold(economy.Gold));
        writer.WriteByte(CityMarketCatalog.StackMaximum);
        // testing.progression retail: the item types of the new House, 30.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) writer.WriteByte(Legacy.Server.Game.Scenario.RetailHouse.ItemTypes); else
        writer.WriteByte(CityMarketCatalog.ItemTypeCapacity);
        // The stack byte written after the gold: the rule's maximum in place of 5.
        if (ItemStacks.Active) writer = ItemStacks.WithStackAt(writer, ItemStacks.SellStackAt);
        for (var i = 0; i < SellItemSlots; i++)
        {
            if (i < slots.Length)
            {
                writer.WriteUInt16(slots[i].ItemId);
                writer.WriteByte((byte)Math.Min(slots[i].Quantity, byte.MaxValue));
                writer.WriteUInt32(sellPriceOf(slots[i].ItemId)!.Value);
            }
            else
            {
                writer.WriteUInt16(0);
                writer.WriteByte(0);
                writer.WriteUInt32(0);
            }
        }
        return writer.ToArray();
    }

    /// <summary>0318: u32 sequence, i32 result, u16 task.</summary>
    public static byte[] BuildSaleResult(int sequence, int result, ushort task)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(SaleResult);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }

    private static uint WireGold(long gold) => (uint)Math.Clamp(gold, 0, CharacterEconomy.MaximumGold);
}
