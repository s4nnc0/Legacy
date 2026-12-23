using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>What the House Loom's work on a gear piece (<see cref="GearCraftLine"/>) changes outside the Loom.</summary>
public static class GearCrafts
{
    private const int RosterHeaderLength = 20;
    private const int RosterRowLength = 8;
    private const int RosterGroupLength = 1 + ClientGearCatalog.RowsPerGroup * RosterRowLength;

    private static GearElementTestingRule _rule = GearElementTestingRule.Off;

    public static GearElementTestingRule Rule => _rule;

    /// <summary>The Wardrobe, ESC → Gear and the stock Wardrobe show the Loom's work (testing.loom on).</summary>
    public static bool InTown => HouseLoom.Rule != LoomTestingRule.Off;

    /// <summary>The PvP launch gives the worn pieces their Loom element (testing.gearElement on).</summary>
    public static bool InBattle => _rule == GearElementTestingRule.On;

    public static void Use(GearElementTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.gearElement must be off or on.");
        _rule = rule;
    }

    /// <summary>The start line of testing.gearElement.</summary>
    public static string StartLine(GearElementTestingRule rule, GearResistTestingRule resist) =>
        $"Gear element: {rule} (" + (rule == GearElementTestingRule.On
            ? "the launch of an Arena, Confront or Melee battle gives each worn head, torso, arms and legs piece the Loom worked on " +
              "its Loom element, level and elemental blue bars in record wire 57..71 instead of its built-in element, also to a battle " +
              "in the separate battle process (LinkLoadout.Resist); a Campaign battle reads no gear element" +
              (resist == GearResistTestingRule.Off ? "; no effect: gearResist is off, no piece resists" : "")
            : "a worn piece resists with its built-in element only") + ").";

    /// <summary>
    /// The gear record of a piece: its line's colour and element, else the Wardrobe's own record (<see cref="GearCloset.Write"/>).
    /// </summary>
    public static LoomWireCodec.GearRecord RecordOf(ushort id, GearCraftLine? line)
    {
        if (line is not null)
            return new LoomWireCodec.GearRecord(id, line.Colour, line.ElementLevel > 0 ? (byte)100 : (byte)1, ElementByte(line));
        var (type, stars) = GearStats.ElementOf(id);
        var element = type is > 0 and <= 5 && stars is > 0 and <= 15;
        return new LoomWireCodec.GearRecord(id, 0, element ? (byte)100 : (byte)1, element ? (byte)(type << 4 | stars) : (byte)0);
    }

    /// <summary>
    /// The state the Loom starts from: the piece's line, else colour 0, its built-in element (at most level 5) and no bar.
    /// </summary>
    public static GearCraftLine StateOf(ushort id, GearCraftLine? line)
    {
        if (line is not null)
            return line;
        var (type, stars) = GearStats.ElementOf(id);
        return type is > 0 and <= 5 && stars > 0
            ? new GearCraftLine(id, 0, (byte)type, (byte)Math.Min(stars, GearCraftLine.MaximumElementLevel), 0)
            : new GearCraftLine(id, 0, 0, 0, 0);
    }

    /// <summary>The element byte of the gear record: type &lt;&lt; 4 | level, 0 without an element.</summary>
    public static byte ElementByte(GearCraftLine line) =>
        line.ElementLevel == 0 ? (byte)0 : (byte)(line.ElementType << 4 | line.ElementLevel);

    public static byte[] Patch(byte[] roster, IReadOnlyList<GearCraftLine> lines)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(lines);
        if (roster.Length != WardrobeWireCodec.RosterPacketLength || lines.Count == 0)
            return roster;
        byte[]? patched = null;
        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
            for (var row = 0; row < ClientGearCatalog.RowsPerGroup; row++)
            {
                var at = RosterHeaderLength + group * RosterGroupLength + 1 + row * RosterRowLength;
                var id = BinaryPrimitives.ReadUInt16BigEndian(roster.AsSpan(at));
                if (id == 0 || LineOf(lines, id) is not { } line)
                    continue;
                patched ??= (byte[])roster.Clone();
                var record = RecordOf(id, line);
                patched[at + 2] = record.Colour;
                patched[at + 4] = record.ElementalDurability;
                patched[at + 5] = record.Element;
            }
        return patched ?? roster;
    }

    /// <summary>
    /// <see cref="Patch(byte[], IReadOnlyList{GearCraftLine})"/> with the character's lines; a failed read leaves the roster as it is.
    /// </summary>
    public static byte[] Patch(byte[] roster, IGameRepository repository, Character character)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(character);
        if (roster is not { Length: WardrobeWireCodec.RosterPacketLength })
            return roster;
        IReadOnlyList<GearCraftLine> lines;
        try
        {
            lines = GearCraftStore.Of(repository, character.AccountId, character.Id);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or TimeoutException)
        {
            ConsoleLog.Warning($"Loom gear: the lines of character {character.Id} were not read ({failure.GetType().Name}); the roster " +
                "shows the built-in elements.");
            return roster;
        }
        return Patch(roster, lines);
    }

    public static GearCraftLine? LineOf(IReadOnlyList<GearCraftLine> lines, ushort id)
    {
        foreach (var line in lines)
            if (line.CatalogId == id)
                return line;
        return null;
    }

    /// <summary>The resistance of the worn pieces (head, torso, arms, legs, cape).</summary>
    public static GearResist ResistOf(ReadOnlySpan<ushort> worn, IReadOnlyList<GearCraftLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var wire = new byte[GearResist.WireLength];
        for (var piece = 0; piece < GearResist.Pieces - 1 && piece < worn.Length; piece++)
        {
            if (worn[piece] == 0)
                continue;
            if (LineOf(lines, worn[piece]) is { } line)
            {
                if (line.ElementLevel == 0)
                    continue;
                wire[piece * 3] = line.ElementType;
                wire[piece * 3 + 1] = line.ElementLevel;
                wire[piece * 3 + 2] = line.Bars;
                continue;
            }
            var (type, stars) = GearStats.ElementOf(worn[piece]);
            if (type is < 1 or > 5 || stars <= 0)
                continue;
            wire[piece * 3] = (byte)type;
            wire[piece * 3 + 1] = (byte)Math.Min(stars, GearResist.MaxLevel);
        }
        return GearResist.FromWire(wire);
    }

    public static ParticipantLoadout? WithResist(ParticipantLoadout? loadout, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (loadout is null || ArenaProtocol.GearResistRule == GearResistTestingRule.Off)
            return loadout;
        var character = loadout.Character;
        ushort[] worn = [character.HeadEquipmentId, character.TorsoEquipmentId, character.ArmsEquipmentId, character.LegsEquipmentId,
            character.CapeEquipmentId];
        IReadOnlyList<GearCraftLine> lines;
        try
        {
            lines = GearCraftStore.Of(repository, character.AccountId, character.Id);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or TimeoutException)
        {
            ConsoleLog.Warning($"Arena launch: the Loom lines of {character.Name} were not read ({failure.GetType().Name}); the built-in " +
                "elements stay.");
            return loadout;
        }
        var crafted = worn.Take(GearResist.Pieces - 1).Where(id => id != 0 && LineOf(lines, id) is not null).ToArray();
        if (crafted.Length == 0)
            return loadout;
        var resist = ResistOf(worn, lines);
        ConsoleLog.Info($"Arena launch: {character.Name} wears Loom gear " +
            string.Join("/", crafted.Select(id => LineOf(lines, id) is { } line
                ? $"{id} {ForgeRules.ElementName(line.ElementType)} {line.ElementLevel} bars {line.Bars}"
                : $"{id}")) + $": resistance {resist}.");
        return loadout with { Resist = resist };
    }
}
