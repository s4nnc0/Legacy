using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>The temper bytes of a room row (<see cref="RoomTemperTestingRule"/>).</summary>
public static partial class ArenaWireCodec
{
    /// <summary>Row wire 83: the first of the five temper bytes.</summary>
    public const int RowTemperOffset = 83;

    private static RoomTemperTestingRule _roomTemper = RoomTemperTestingRule.Off;

    /// <summary>What every room row carries at wire 83..87 (testing.roomTemper, set once at start).</summary>
    public static RoomTemperTestingRule RoomTemperRule => _roomTemper;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void UseRoomTemper(RoomTemperTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.roomTemper must be off or caps.");
        _roomTemper = rule;
    }

    /// <summary>The start line of the rule; <paramref name="temper"/> is the battle's own temper rule.</summary>
    public static string RoomTemperStartLine(RoomTemperTestingRule rule, TemperTestingRule temper) =>
        $"Room temper flags: {rule} (" + (rule == RoomTemperTestingRule.Caps
            ? "room row wire 83..87 carry the Attack, Damage, Defense, Life and Musou caps of the weapon record the launch " +
              "freezes for the seat, so Battle Preparations → Weapon Info names each capped stat's flask ring position" +
              (temper == TemperTestingRule.Off ? "; no effect: temper is off, every row carries zeros as the battle's world does" : "")
            : "room row wire 83..87 stay 0: Weapon Info shows ???? on every stat position") + ").";

    private static void WriteTemper(byte[] row, RoomPlayer player)
    {
        if (_roomTemper == RoomTemperTestingRule.Off)
            return;
        var record = ArenaProtocol.RoomTemperOf(player.Character, player.Pick);
        row[RowTemperOffset] = record.AttackCap;
        row[RowTemperOffset + 1] = record.DamageCap;
        row[RowTemperOffset + 2] = record.DefenseCap;
        row[RowTemperOffset + 3] = record.LifeCap;
        row[RowTemperOffset + 4] = record.MusouCap;
    }
}
