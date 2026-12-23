using Legacy.Server.Configuration;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// testing.itemStacks: the most of one item a character holds, set once at start (both roles; nothing of a battle reads it).
/// </summary>
public static class ItemStacks
{
    /// <summary>The Large Tool Chest's capacity: LoadData/4003/0000.bin table 1 template 68, byte +4 = 0x32 (26:1008).</summary>
    public const byte ToolChestMaximum = 50;

    /// <summary>The most a u8 quantity holds.</summary>
    public const byte ClientMaximum = 255;

    /// <summary>Gems 1..5: the client's own limit.</summary>
    public const byte GemMaximum = 50;

    /// <summary>
    /// Byte of the stack maximum in 0A0B 113, 123 and 226: opcode, sequence, result, task, u32 gold or points, u8 held types, u8 cap.
    /// </summary>
    public const int CatalogStackAt = 18;

    /// <summary>Byte of the stack maximum in 0A0B 117: opcode, sequence, result, task, u32 gold, then the stack byte.</summary>
    public const int SellStackAt = 16;

    /// <summary>First of the two header bytes of a shelf: after opcode, sequence, result and task.</summary>
    public const int ShelfHeaderAt = 12;

    private static volatile ItemStacksTestingRule _rule = ItemStacksTestingRule.Five;

    public static ItemStacksTestingRule Rule => _rule;

    // testing.progression retail: true with the rule five, the stack of Scenario.RetailSheet.
    /// <summary>The test of the hooks: false under five.</summary>
    public static bool Active => ProgressionRules.Retail || _rule != ItemStacksTestingRule.Five;

    public static void Use(ItemStacksTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.itemStacks must be five, toolChest or clientMax; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The stack byte of the catalogs: 5, 50 or 255.</summary>
    public static byte WireMaximum => ProgressionRules.Retail ? Legacy.Server.Game.Scenario.RetailSheet.StackMaximum : _rule switch
    {
        ItemStacksTestingRule.ToolChest => ToolChestMaximum,
        ItemStacksTestingRule.ClientMax => ClientMaximum,
        _ => CityMarketCatalog.StackMaximum,
    };

    public static int MaximumOf(ushort itemId) => itemId is >= 1 and <= 5 ? GemMaximum : WireMaximum;

    /// <summary>The first header byte of a shelf: 50 on the Gems shelf (224, ids 1..5 only), else <see cref="WireMaximum"/>.</summary>
    public static byte ShelfMaximumOf(ushort task) => task == CityMainCommands.GemsShelf ? GemMaximum : WireMaximum;

    public static NetworkPacketWriter WithStackAt(NetworkPacketWriter written, int index)
    {
        ArgumentNullException.ThrowIfNull(written);
        var bytes = written.WrittenSpan.ToArray();
        if (index < 0 || index >= bytes.Length || bytes[index] != CityMarketCatalog.StackMaximum)
            throw new InvalidOperationException($"Item stacks: no stack byte {CityMarketCatalog.StackMaximum} at {index} of the {bytes.Length} bytes written.");
        bytes[index] = WireMaximum;
        return Rewritten(bytes);
    }

    public static NetworkPacketWriter WithShelfHeader(NetworkPacketWriter written, ushort task)
    {
        ArgumentNullException.ThrowIfNull(written);
        var bytes = written.WrittenSpan.ToArray();
        if (bytes.Length != ShelfHeaderAt + 2 || bytes[ShelfHeaderAt] != 0 || bytes[ShelfHeaderAt + 1] != 0)
            throw new InvalidOperationException($"Item stacks: no shelf header 0, 0 at {ShelfHeaderAt} of the {bytes.Length} bytes written.");
        bytes[ShelfHeaderAt] = ShelfMaximumOf(task);
        // testing.progression retail: the item types of the new House, 30.
        if (ProgressionRules.Retail) bytes[ShelfHeaderAt + 1] = Legacy.Server.Game.Scenario.RetailHouse.ItemTypes; else
        bytes[ShelfHeaderAt + 1] = CityMarketCatalog.ItemTypeCapacity;
        return Rewritten(bytes);
    }

    private static NetworkPacketWriter Rewritten(byte[] bytes)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteBytes(bytes);
        return writer;
    }

    /// <summary>The start line of testing.itemStacks.</summary>
    public static string StartLine(ItemStacksTestingRule rule) =>
        $"Item stacks: {rule} (" + (rule == ItemStacksTestingRule.Five
            ? $"{CityMarketCatalog.StackMaximum} of an item, gems {GemMaximum}, Ore {HouseForge.OreMaximum}; the catalogs send " +
              $"{CityMarketCatalog.StackMaximum} and the item shelves 0, 0"
            : $"{(rule == ItemStacksTestingRule.ToolChest ? ToolChestMaximum : ClientMaximum)} of every item but the gems and Ore" +
              (rule == ItemStacksTestingRule.ToolChest ? ", the Large Tool Chest's capacity" : ", the most a u8 quantity of the client holds") +
              ": the Merchant's and the Antiques Dealer's catalogs, Sell Items and the Broker's item listing send it and the " +
              "purchases are checked against it; the item shelves and Battle Preparations show it (the Gems shelf " +
              $"{GemMaximum}) over {CityMarketCatalog.ItemTypeCapacity} item types; gems {GemMaximum}, Ore {HouseForge.OreMaximum} " +
              $"and {CityMarketCatalog.ItemTypeCapacity} item types unchanged") + ").";
}
