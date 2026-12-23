using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static partial class LieutenantCatalog
{
    public const int MaximumRecords = 16;
    public const ushort GenericWeapon = 61;

    private static LieutenantChoiceTestingRule _rule = LieutenantChoiceTestingRule.Off;

    private static readonly (byte Index, string Name, byte Type)[] Entries =
    [
        (1, "Officer", 0),
        (2, "Clerk", 1),
        (3, "Officer (own weapon)", 0),
    ];

    public static LieutenantChoiceTestingRule Rule => _rule;

    /// <summary>The rule, only when lieutenants are on in battle (set once at start).</summary>
    public static void Use(LieutenantChoiceTestingRule rule, LieutenantTestingRule lieutenants) =>
        _rule = lieutenants == LieutenantTestingRule.Off ? LieutenantChoiceTestingRule.Off : rule;

    public static bool Accepts(byte index) => _rule != LieutenantChoiceTestingRule.Off && Offered().Any(entry => entry.Index == index);

    /// <summary>0 and 0xFF are none; a catalog index stays.</summary>
    public static byte Normalize(byte index) => Accepts(index) ? index : (byte)0;

    /// <summary>The seat's weapon for entry 3.</summary>
    private static ushort WeaponFor(byte index, ushort seatWeapon) =>
        index == 3 && ParticipantLoadout.IsPlayerWeapon(seatWeapon) ? seatWeapon : GenericWeapon;

    public static LieutenantEntry? Entry(byte index, ushort seatWeapon) =>
        !Accepts(index) ? null
        : AnimalEntry(index) is { } animal ? LieutenantSkills.WithSkills(animal)
        : Entries.First(entry => entry.Index == index) is var found
            ? LieutenantSkills.WithSkills(new LieutenantEntry(found.Index, found.Name, found.Type, WeaponFor(index, seatWeapon)))
            : null;

    /// <summary>At the launch: the seat's choice with its frozen weapon, or null (the generic lieutenant).</summary>
    public static LieutenantEntry? Freeze(byte index, ushort seatWeapon, int participant, List<string> notes)
    {
        if (index == 0)
            return null;
        if (Entry(index, seatWeapon) is not { } entry)
        {
            notes.Add($"p{participant}: lieutenant {index} is not offered, the generic one instead");
            return null;
        }
        ConsoleLog.Info($"Arena launch: p{participant} takes lieutenant {entry.Index} {entry.Name} (" +
            (ArenaMatch.BattleLogRule == BattleLogTestingRule.Split ? $"type {entry.Type}, weapon {entry.Weapon}, Life {entry.MaxLife}"
                : $"weapon {entry.Weapon}, Life {LieutenantEntry.Life}") + "): record flag 8, wire 314..392.");
        return entry;
    }

    /// <summary>Task 7 with the catalog: the three records (the third with the seat's current weapon).</summary>
    public static byte[] BuildPage(int sequence, ushort seatWeapon, bool animals = true)
    {
        var offered = Offered(animals);
        if (offered.Count > MaximumRecords)
            throw new InvalidOperationException("Task 7 holds at most 16 records.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(ArenaWireCodec.LieutenantsTask);
        writer.WriteByte((byte)offered.Count);
        writer.WriteByte(ArenaWireCodec.NoLieutenant);
        writer.WriteByte(ArenaWireCodec.NoLieutenant);
        foreach (var (index, _, _) in offered)
        {
            writer.WriteByte(index);
            writer.WriteBytes(Entry(index, seatWeapon)!.Block());
        }
        return writer.ToArray();
    }

    /// <summary>Task 7 in a room when the catalog is on.</summary>
    public static bool TryPage(GameSessionContext session, int sequence, ArenaRoomRegistry.Room room, ushort seatWeapon, out byte[] packet)
    {
        packet = [];
        if (_rule == LieutenantChoiceTestingRule.Off)
            return false;
        var animals = AnimalsIn(room);
        packet = BuildPage(sequence, seatWeapon, animals);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations lieutenants: " +
            (ArenaMatch.BattleLogRule == BattleLogTestingRule.Split ? OfferedLine(animals, seatWeapon)
                : $"1 Officer, 2 Clerk, 3 Officer with weapon {WeaponFor(3, seatWeapon)} (lent)."));
        return true;
    }
}
