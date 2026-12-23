using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>0A0B replies that open the Tailor, Broker and Quest panels of the Market NPCs.</summary>
public static class CityMarketWindowWireCodec
{
    public const ushort ActivateGearTask = 192;
    public const ushort RepairGearTask = 321;
    public const ushort QuestTask = 180;
    public const ushort BrokerWeaponsTask = 128;
    public const ushort BrokerGearTask = 129;
    public const ushort BrokerItemsTask = 130;
    public const ushort ListWeaponsTask = 132;
    public const ushort ListGearTask = 133;
    public const ushort ListItemsTask = 134;

    public const int GearGroups = 5;
    public const int GearRowsPerGroup = 90;

    public const int BrokerWeaponFilterLength = 0x1B1;

    /// <summary>Gem and item slots of the Broker item listing.</summary>
    public const int ListingGemSlots = 5;
    public const int ListingItemSlots = 110;

    public static byte[] BuildActivateGear(int sequence, long gold, byte gender)
    {
        var writer = Begin(sequence, ActivateGearTask);
        writer.WriteUInt32(WireGold(gold));
        writer.WriteByte(gender);
        writer.WriteBytes(new byte[5 * 4]);
        for (var group = 0; group < GearGroups; group++)
        {
            writer.WriteByte(0);
            writer.WriteBytes(new byte[GearRowsPerGroup * (7 + 1 + 4)]);
        }
        return writer.ToArray();
    }

    public static byte[] BuildQuestOffer(int sequence)
    {
        var writer = Begin(sequence, QuestTask);
        writer.WriteBytes(new byte[9]);
        return writer.ToArray();
    }

    public static byte[] BuildBrokerSearch(int sequence, ushort task, long gold)
    {
        if (task is not (BrokerWeaponsTask or BrokerGearTask or BrokerItemsTask))
            throw new ArgumentOutOfRangeException(nameof(task));
        var writer = Begin(sequence, task);
        writer.WriteUInt32(WireGold(gold));
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        var filter = task == BrokerWeaponsTask ? BrokerWeaponFilterLength : 0;
        writer.WriteUInt32((uint)filter);
        writer.WriteBytes(new byte[filter]);
        return writer.ToArray();
    }

    public static byte[] BuildWeaponListing(int sequence, long gold, IReadOnlyList<ArmoryRosterEntry> weapons)
    {
        var roster = ArmoryWireCodec.BuildRoster(sequence, weapons).Packet;
        // Armory roster: opcode 2, sequence 4, result 4, task 2, mode 1, owned 4, capacity 4, header 7, rows, 0x48.
        var writer = BeginListing(sequence, ListWeaponsTask, gold);
        writer.WriteBytes(roster.AsSpan(13, 8));
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        writer.WriteBytes(roster.AsSpan(21));
        return writer.ToArray();
    }

    public static byte[] BuildGearListing(int sequence, long gold, byte gender)
    {
        var writer = BeginListing(sequence, ListGearTask, gold);
        writer.WriteUInt32(0);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(gender);
        for (var group = 0; group < GearGroups; group++)
        {
            writer.WriteByte(0);
            // Bytes 21..24, the u32 after the gold: the capacity a body part, set once.
            if (GearSlots.Active && group == 0) writer = GearSlots.WithCapacityAt(writer, GearSlots.ListingCapacityAt);
            writer.WriteBytes(new byte[GearRowsPerGroup * 8]);
        }
        return writer.ToArray();
    }

    public static byte[] BuildItemListing(int sequence, CharacterEconomy economy)
    {
        ArgumentNullException.ThrowIfNull(economy);
        var held = economy.Items.Where(item => item.Quantity > 0).OrderBy(item => item.ItemId).ToArray();
        var gems = held.Where(item => item.ItemId is >= 1 and <= 5).ToArray();
        var items = held.Where(item => item.ItemId > 5).Take(ListingItemSlots).ToArray();
        var writer = BeginListing(sequence, ListItemsTask, economy.Gold);
        writer.WriteUInt32(0);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        if (ItemStacks.Active) writer.WriteByte(ItemStacks.WireMaximum); else
        writer.WriteByte(CityMarketCatalog.StackMaximum);
        // testing.progression retail: the item types of the new House, 30.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) writer.WriteByte(Legacy.Server.Game.Scenario.RetailHouse.ItemTypes); else
        writer.WriteByte(CityMarketCatalog.ItemTypeCapacity);
        WriteSlots(writer, gems, ListingGemSlots);
        WriteSlots(writer, items, ListingItemSlots);
        return writer.ToArray();
    }

    private static void WriteSlots(NetworkPacketWriter writer, IReadOnlyList<ItemStack> stacks, int slots)
    {
        for (var slot = 0; slot < slots; slot++)
        {
            writer.WriteUInt16(slot < stacks.Count ? stacks[slot].ItemId : (ushort)0);
            writer.WriteByte(slot < stacks.Count ? (byte)Math.Min(stacks[slot].Quantity, byte.MaxValue) : (byte)0);
        }
    }

    public static byte[] BuildActionRefusal(int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(-1);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }

    private static NetworkPacketWriter BeginListing(int sequence, ushort task, long gold)
    {
        var writer = Begin(sequence, task);
        writer.WriteByte(0);
        writer.WriteUInt32(1);
        writer.WriteUInt32(WireGold(gold));
        return writer;
    }

    private static NetworkPacketWriter Begin(int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        return writer;
    }

    private static uint WireGold(long gold) => (uint)Math.Clamp(gold, 0, CharacterEconomy.MaximumGold);
}
