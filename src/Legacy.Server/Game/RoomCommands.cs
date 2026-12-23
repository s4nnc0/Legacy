using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary><see cref="RoomCommandsTestingRule"/>: two commands of the battle rooms and their lists.</summary>
public static class RoomCommands
{
    /// <summary>The seconds the player who was removed has for its own 080D (the client sends it 3.0 s after 6D0D).</summary>
    public const int WaitSeconds = 30;

    /// <summary>The milliseconds between two removals of one leader; a sooner 0812 is refused.</summary>
    public const int RemovalMilliseconds = 500;

    private static volatile RoomCommandsTestingRule _rule = RoomCommandsTestingRule.Off;

    /// <summary>The clock of <see cref="RemovalMilliseconds"/> in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>The wait before the server itself sends the player back to its town.</summary>
    internal static TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(WaitSeconds);

    /// <summary>The rule of every request afterwards (testing.roomCommands, set once at start in both roles).</summary>
    public static RoomCommandsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != RoomCommandsTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(RoomCommandsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.roomCommands must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.roomCommands.</summary>
    public static string StartLine() => _rule == RoomCommandsTestingRule.Off
        ? "Room commands: Off (0812 Force to leave is swallowed and a second 1201 of one entry is refused)."
        : "Room commands: Retail (0812 of the first player of a team in an Arena, Melee or Mock room that has not launched: the " +
          "described player of its own team it names leaves the room, 0812 with its name to the leader, 6D0D to the player and to " +
          $"the others; at most one in {RemovalMilliseconds} ms; the player's own 080D takes it to its town, after {WaitSeconds} s " +
          "without one the server's 680B; any other 0812 gets -1; 1201 of the Marshal's Melee after its room list gets the " +
          "battlefields again; 0801 of the Melee Receptionist stays refused, its class asks for 0802 next).";
}
