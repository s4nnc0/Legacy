using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Native task 125.</summary>
public static class CityFurnitureWireCodec
{
    public const ushort Task = CityNpcMenus.AntiquesFurniture;
    public const ushort PurchaseResult = 0x032B;
    public const int Full = unchecked((int)0xFFFF091A);
    public const int InsufficientAP = unchecked((int)0xFFFF091C);
    public const int Changed = unchecked((int)0xFFFF091B);
    public const int Failure = -1;

    public static byte[] Catalog(int sequence, CharacterEconomy economy, Scene house,
        IReadOnlyList<HouseFurnitureItem> rows, IReadOnlyList<ushort> offers)
    {
        if (offers.Count is 0 or > CityFurnitureCatalog.MaximumNativeRows ||
            offers.Any(id => !CityFurnitureCatalog.Valid(id)))
            throw new ArgumentOutOfRangeException(nameof(offers));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(Task);
        writer.WriteUInt32(Points(economy.LegacyPoints));
        writer.WriteUInt16((ushort)offers.Count);
        writer.WriteUInt16((ushort)rows.Count);
        writer.WriteUInt16((ushort)CityFurnitureCatalog.HouseLimit(house));
        writer.WriteUInt16((ushort)CityFurnitureCatalog.ArmorySlotsOf(rows));
        writer.WriteUInt16(CityFurnitureCatalog.ArmoryCapacity);
        foreach (var id in CityFurnitureCatalog.Wardrobes)
            writer.WriteByte(Count(rows, id));
        foreach (var id in CityFurnitureCatalog.StorageChests)
            writer.WriteByte(Count(rows, id));
        foreach (var id in CityFurnitureCatalog.Shelves)
            writer.WriteByte(Count(rows, id));
        // Garden models aren't traded in this household panel.
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte((byte)(CityFurnitureCatalog.CountOf(rows, 60) + CityFurnitureCatalog.CountOf(rows, 62) > 0 ? 1 : 0));
        foreach (var id in offers)
        {
            writer.WriteUInt16(id);
            writer.WriteUInt32(CityFurnitureCatalog.Price);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }

    public static bool TryParsePurchase(ReadOnlySpan<byte> packet, out ushort id)
    {
        id = 0;
        if (packet.Length != 17 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != Task ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != 2)
            return false;
        id = BinaryPrimitives.ReadUInt16BigEndian(packet[15..]);
        return CityFurnitureCatalog.Valid(id);
    }

    public static byte[] Answer(int sequence, int code, ushort id, long points)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PurchaseResult);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        writer.WriteUInt16(id);
        writer.WriteUInt32(Points(points));
        return writer.ToArray();
    }

    private static uint Points(long value) => (uint)Math.Clamp(value, 0, int.MaxValue);
    private static byte Count(IReadOnlyList<HouseFurnitureItem> rows, ushort id) =>
        (byte)Math.Min(byte.MaxValue, CityFurnitureCatalog.CountOf(rows, id));
}
