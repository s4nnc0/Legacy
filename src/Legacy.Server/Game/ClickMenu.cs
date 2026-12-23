using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class ClickMenu
{
    /// <summary>Rows the builder's buffers can hold.</summary>
    public const int MaximumRows = 64;

    // Furniture template ids, as scene-routes.json places them in the House.
    private const ushort Bed = 1;
    private const ushort Desk = 2;
    private const ushort Wardrobe = 3;
    private const ushort Bookshelf = 4;
    private const ushort Armory = 5;
    private const ushort AwardsChest = 6;
    private const ushort WarRecords = 8;
    private const ushort ItemShelf = 14;

    internal static bool HouseVariants => TailorGearPreview.Enabled;

    // Furniture shop: every native House Wardrobe variant offers the Wardrobe's 144.
    /// <summary>The rows each piece of furniture offers.</summary>
    public static IReadOnlyList<ushort>? FurnitureRows(int templateId) => (Legacy.Server.Configuration.ProgressionRules.Retail || HouseVariants) && Legacy.Server.Game.Scenario.RetailHouse.IsWardrobe(templateId) ? [144] : templateId switch
    {
        // 73 Quit, 74 Reincarnate, 75 Transfer - the Bed is where a session ends.
        Bed => [73, 74, 75],
        9 or 10 or 11 when HouseVariants => [73, 74, 75],
        // 157 Inbox, 158 Outbox, 156 New Message.
        Desk => [157, 158, 156],
        43 when HouseVariants => [157, 158, 156],
        // 148 Equip is the Title list; 151 Results is the record that goes with it.
        AwardsChest => [148, 151],
        // 230 Special Items, 231 Support Items, 224 Gems.
        ItemShelf => [230, 231, 224],
        15 or 50 when HouseVariants => [230, 231, 224],
        WarRecords => [151, 216, 153, 207, 208],
        // 294 Chronicles, 295 Chronicles Record.
        Bookshelf => [294, 295],
        // Only Equip has a server handler.
        Wardrobe => [144],
        // The Armory carries the weapon-catalog gate, so its rows are handed out by the click itself rather than from here.
        Armory => null,
        _ => null
    };

    /// <summary>140 Equip is the implemented Armory row.</summary>
    public static IReadOnlyList<ushort> ArmoryRows { get; } = [140];

    /// <summary>The label used in the log, so a click that opens no menu still says which piece of furniture it landed on.</summary>
    public static string NameForTemplate(int templateId) => templateId switch
    {
        Bed => "Bed",
        Desk => "Desk",
        Wardrobe => "Wardrobe",
        Bookshelf => "Bookshelf",
        Armory => "Armory",
        AwardsChest => "Awards Chest",
        WarRecords => "War Records",
        ItemShelf => "Item Shelf",
        _ => "template " + templateId.ToString()
    };

    /// <summary>Takes the menu away again.</summary>
    public static byte[] Close() => Build(0, [], closing: true);

    public static byte[] Build(int requestId, IReadOnlyList<ushort> commands) =>
        Build(requestId, commands, closing: false);

    private static byte[] Build(
        int requestId,
        IReadOnlyList<ushort> commands,
        bool closing)
    {
        if (commands.Count > MaximumRows || (commands.Count == 0 && !closing))
            throw new ArgumentOutOfRangeException(nameof(commands));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneMenu);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteByte((byte)commands.Count);
        foreach (var command in commands)
        {
            // Above 489 the client keeps the row but skips its label, so the slot renders whatever text the previous menu left in it.
            if (command > 489)
                throw new ArgumentOutOfRangeException(nameof(commands));
            writer.WriteUInt16(command);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }
}
