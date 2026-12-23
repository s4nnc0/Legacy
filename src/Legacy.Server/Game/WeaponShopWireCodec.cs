using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of <see cref="WeaponShop"/>.</summary>
public static class WeaponShopWireCodec
{
    public const ushort ShopTask = CityNpcMenus.BrokerWeapons;
    public const ushort SellTask = CityNpcMenus.SellWeapons;
    public const ushort DiscardTask = 141;
    public const ushort PurchaseResultOpcode = 0x1406;
    public const uint SearchCommand = 7, PurchaseCommand = 6;
    public const int SearchPayloadLength = 29, PurchasePayloadLength = 21;
    public const int RequestHeaderLength = 15;
    public const int SearchRowLength = 4 + ArmoryWireCodec.RecordLength - 1 + 8;
    public const int MaximumRows = ClientWeaponCatalog.ArmoryWireCapacity - 1;

    public const int DataAccessError = unchecked((int)0xFFFF0979);
    public const int PriceChanged = unchecked((int)0xFFFF097A);
    public const int InsufficientGold = unchecked((int)0xFFFF0977);
    public const int InventoryChanged = unchecked((int)0xFFFF0976);
    public const int ArmoryFull = unchecked((int)0xFFFF097F);

    /// <summary>A row of the Sell and Discard lists: token 0 is the equipped weapon.</summary>
    public sealed record OwnRow(byte Token, WeaponInstance Instance, ClientWeaponDefinition Definition, uint Price);

    public sealed record SearchRequest(int Sequence, byte Mode, int Target, uint Kind, uint Key, byte Variant, byte MinimumIndex,
        byte MaximumIndex, uint MaximumPrice);

    public sealed record PurchaseRequest(int Sequence, byte Mode, int Target, uint Kind, uint Listing, ushort CatalogId,
        byte Quantity, uint Price, ushort Fee);

    public sealed record DiscardRequest(int Sequence, byte Mode, int Target, byte Token);

    /// <summary>The opening of task 128: gold, fee 0, the Status byte and the flags.</summary>
    public static byte[] BuildShopOpening(int sequence, long gold, byte status, byte[] flags)
    {
        ArgumentNullException.ThrowIfNull(flags);
        if (flags.Length != CityMarketWindowWireCodec.BrokerWeaponFilterLength)
            throw new ArgumentOutOfRangeException(nameof(flags));
        var writer = Begin(GameOpcode.SceneTaskData, sequence, 0, ShopTask);
        writer.WriteUInt32(Gold(gold));
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(status);
        writer.WriteUInt32((uint)flags.Length);
        writer.WriteBytes(flags);
        return writer.ToArray();
    }

    /// <summary>The subcommand of a task-128 0A03 (the payload's first u32), or null when the packet carries none.</summary>
    public static uint? CommandOf(ReadOnlySpan<byte> packet) =>
        packet.Length >= RequestHeaderLength + 4 ? BinaryPrimitives.ReadUInt32BigEndian(packet[RequestHeaderLength..]) : null;

    public static SearchRequest? TryParseSearch(ReadOnlySpan<byte> packet)
    {
        if (!IsAction(packet, ShopTask, SearchPayloadLength) || CommandOf(packet) != SearchCommand)
            return null;
        var payload = packet[RequestHeaderLength..];
        return new SearchRequest(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]),
            BinaryPrimitives.ReadUInt32BigEndian(payload[4..]), BinaryPrimitives.ReadUInt32BigEndian(payload[8..]), payload[12], payload[13],
            payload[14], BinaryPrimitives.ReadUInt32BigEndian(payload[21..]));
    }

    public static PurchaseRequest? TryParsePurchase(ReadOnlySpan<byte> packet)
    {
        if (!IsAction(packet, ShopTask, PurchasePayloadLength) || CommandOf(packet) != PurchaseCommand)
            return null;
        var payload = packet[RequestHeaderLength..];
        return new PurchaseRequest(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]),
            BinaryPrimitives.ReadUInt32BigEndian(payload[4..]), BinaryPrimitives.ReadUInt32BigEndian(payload[8..]),
            BinaryPrimitives.ReadUInt16BigEndian(payload[12..]), payload[14], BinaryPrimitives.ReadUInt32BigEndian(payload[15..]),
            BinaryPrimitives.ReadUInt16BigEndian(payload[19..]));
    }

    public static DiscardRequest? TryParseDiscard(ReadOnlySpan<byte> packet) =>
        IsAction(packet, DiscardTask, 1)
            ? new DiscardRequest(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]),
                packet[RequestHeaderLength])
            : null;

    /// <summary>The 0A03 reply to a search: gold, fee 0, capacity, owned and the rows (at most 100).</summary>
    public static byte[] BuildSearchResult(int sequence, long gold, int capacity, int owned, IReadOnlyList<WeaponShopStock.Offer> offers)
    {
        ArgumentNullException.ThrowIfNull(offers);
        if (offers.Count > WeaponShopStock.MaximumResults)
            throw new ArgumentOutOfRangeException(nameof(offers), "A search reply holds at most 100 rows.");
        var writer = Begin(GameOpcode.SceneTaskAction, sequence, 0, ShopTask);
        writer.WriteUInt32(Gold(gold));
        writer.WriteUInt16(0);
        writer.WriteUInt32((uint)capacity);
        writer.WriteUInt32((uint)owned);
        writer.WriteByte((byte)offers.Count);
        foreach (var offer in offers)
        {
            writer.WriteUInt32(offer.Listing);
            writer.WriteBytes(Record(1, WeaponInstance.CreateFresh(offer.Definition.CatalogId, offer.Definition.CatalogId, offer.Definition.Rank),
                offer.Definition).AsSpan(1));
            writer.WriteUInt32(offer.Price);
            writer.WriteUInt32(0);
        }
        return writer.ToArray();
    }

    /// <summary>0x1406: sequence, result, kind 0, the catalog id, 1 and the gold, for every result.</summary>
    public static byte[] BuildPurchaseResult(int sequence, int result, ushort catalogId, long gold)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PurchaseResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt32(0);
        writer.WriteUInt16(catalogId);
        writer.WriteByte(1);
        writer.WriteUInt32(Gold(gold));
        return writer.ToArray();
    }

    /// <summary>The 0A0B list of task 115: capacity, gold, 7 header bytes, the rows with their prices and 0x48.</summary>
    public static byte[] BuildSellList(int sequence, int capacity, long gold, IReadOnlyList<OwnRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaximumRows)
            throw new ArgumentOutOfRangeException(nameof(rows));
        var writer = Begin(GameOpcode.SceneTaskData, sequence, 0, SellTask);
        writer.WriteUInt32((uint)capacity);
        writer.WriteUInt32(Gold(gold));
        writer.WriteBytes(new byte[7]);
        foreach (var row in rows)
        {
            writer.WriteBytes(Record(row.Token, row.Instance, row.Definition));
            writer.WriteUInt32(row.Price);
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return writer.ToArray();
    }

    /// <summary>The 0A0B list of task 141 (the Armory roster form): Status, owned, capacity, 7 header bytes, the rows and 0x48.</summary>
    public static byte[] BuildDiscardList(int sequence, byte status, int owned, int capacity, IReadOnlyList<OwnRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaximumRows)
            throw new ArgumentOutOfRangeException(nameof(rows));
        var writer = Begin(GameOpcode.SceneTaskData, sequence, 0, DiscardTask);
        writer.WriteByte(status);
        writer.WriteInt32(owned);
        writer.WriteInt32(capacity);
        writer.WriteBytes(new byte[7]);
        foreach (var row in rows)
            writer.WriteBytes(Record(row.Token, row.Instance, row.Definition));
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return writer.ToArray();
    }

    /// <summary>The 0A03 reply to a discard: owned, capacity, the discarded catalog id, 7 header bytes, the new rows and 0x48.</summary>
    public static byte[] BuildDiscardResult(int sequence, int owned, int capacity, ushort discarded, IReadOnlyList<OwnRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaximumRows)
            throw new ArgumentOutOfRangeException(nameof(rows));
        var writer = Begin(GameOpcode.SceneTaskAction, sequence, 0, DiscardTask);
        writer.WriteInt32(owned);
        writer.WriteInt32(capacity);
        writer.WriteUInt16(discarded);
        writer.WriteBytes(new byte[7]);
        foreach (var row in rows)
            writer.WriteBytes(Record(row.Token, row.Instance, row.Definition));
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return writer.ToArray();
    }

    /// <summary>{opcode, sequence, −1, task}: the negative branch every listener takes before a task's parser.</summary>
    public static byte[] BuildRefusal(GameOpcode opcode, int sequence, ushort task) => Begin(opcode, sequence, -1, task).ToArray();

    public static byte[] Record(byte token, WeaponInstance instance, ClientWeaponDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(definition);
        var shown = definition.IsReleased ? definition : definition with { Availability = 1 };
        var record = ArmoryWireCodec.BuildRecord(token == 0 ? (byte)1 : token,
            new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), shown));
        record[0] = token;
        return record;
    }

    private static bool IsAction(ReadOnlySpan<byte> packet, ushort task, int payloadLength) =>
        packet.Length == RequestHeaderLength + payloadLength &&
        BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTaskAction &&
        BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == task &&
        BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) == payloadLength;

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int result, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(task);
        return writer;
    }

    private static uint Gold(long gold) => (uint)Math.Clamp(gold, 0, CharacterEconomy.MaximumGold);
}
