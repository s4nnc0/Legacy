using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// testing.gearSlots: the gear slots of a body part, set once at start in both roles (nothing of a battle reads it: a battle takes the five
/// worn ids only).
/// </summary>
public static class GearSlots
{
    public const int Capacity = ClientGearCatalog.RowsPerGroup;

    /// <summary>The capacity u32 of the Wardrobe roster: opcode, sequence, result, task, an empty C string, u16, the sex byte.</summary>
    public const int RosterCapacityAt = 16;

    /// <summary>
    /// The capacity u32 of the Broker's gear listing (133): opcode, sequence, result, task, u8 state, u32 kind, u32 gold.
    /// </summary>
    public const int ListingCapacityAt = 21;

    private static volatile GearSlotsTestingRule _rule = GearSlotsTestingRule.Off;

    public static GearSlotsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool Active => _rule == GearSlotsTestingRule.Max;

    public static void Use(GearSlotsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.gearSlots must be off or max; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>
    /// The list's first 90 rows (the client's 90 a part); a worn piece that is not among them follows the first 89 as row 90, so the pick
    /// the client marks and sends back is its own row.
    /// </summary>
    public static ushort[] FixedPageOf(ushort[] list, ushort worn)
    {
        ArgumentNullException.ThrowIfNull(list);
        var inside = worn == 0 || Array.IndexOf(list, worn, 0, Math.Min(list.Length, Capacity)) >= 0;
        var count = Math.Min(list.Length, inside ? Capacity : Capacity - 1);
        var rows = new ushort[count + (inside ? 0 : 1)];
        Array.Copy(list, rows, count);
        if (!inside)
            rows[count] = worn;
        return rows;
    }

    public static void WriteCapacity(byte[] packet, int index)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (index < 0 || index + 4 > packet.Length || BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(index)) != 0)
            throw new InvalidOperationException($"Gear slots: no capacity 0 at {index} of the {packet.Length} bytes.");
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(index), Capacity);
    }

    /// <summary>The bytes written so far with the capacity u32 at <paramref name="index"/> (<see cref="WriteCapacity"/>).</summary>
    public static NetworkPacketWriter WithCapacityAt(NetworkPacketWriter written, int index)
    {
        ArgumentNullException.ThrowIfNull(written);
        var bytes = written.WrittenSpan.ToArray();
        WriteCapacity(bytes, index);
        var writer = new NetworkPacketWriter();
        writer.WriteBytes(bytes);
        return writer;
    }

    /// <summary>Tailor ▸ Repair's empty blob with the capacity in its last four bytes.</summary>
    public static byte[] TailorRepairBlob()
    {
        var blob = new byte[NpcServiceWireCodec.TailorEmptyBlobLength];
        WriteCapacity(blob, blob.Length - 4);
        return blob;
    }

    /// <summary>The start line of testing.gearSlots.</summary>
    public static string StartLine(GearSlotsTestingRule rule, GearClosetTestingRule closet, GearClosetPagesTestingRule pages) =>
        $"Gear slots: {rule} (" + (rule == GearSlotsTestingRule.Max
            ? $"the Wardrobe, ESC -> Gear, the Broker's gear listing and Tailor > Repair say {Capacity} pieces a body part, the most " +
              "the client lists and the largest retail Wardrobe; " + (closet == GearClosetTestingRule.Rows
                  ? $"gearCloset rows: the stock Wardrobe lists up to {Capacity} pieces"
                  : pages == GearClosetPagesTestingRule.Fixed
                      ? $"the closet's fixed page is its first {Capacity} rows, a worn piece outside them row {Capacity} after the first {Capacity - 1}"
                      : $"gearClosetPages rotate: every page holds up to {Capacity} rows")
            : $"the Wardrobe, ESC -> Gear, the Broker's gear listing and Tailor > Repair say capacity 0; the closet's fixed page is " +
              $"{Capacity - 1} rows, a worn piece outside them row {Capacity}") + ").";
}
