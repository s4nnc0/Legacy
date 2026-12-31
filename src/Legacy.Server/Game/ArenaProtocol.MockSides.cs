using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The side of the Clerk's Mock Battle (<see cref="MockSidesTestingRule"/>).</summary>
public static partial class ArenaProtocol
{
    internal const int TeamFull = unchecked((int)0xFFFF107E);

    /// <summary>The refusal of <c>ArenaRoomRegistry.TryJoin</c> when the required team already holds four players.</summary>
    private const string RoomFullRefusal = "room is full";

    private static volatile MockSidesTestingRule _mockSides = MockSidesTestingRule.Fewest;

    /// <summary>Which team a Mock Battle joiner takes (testing.mockSides).</summary>
    public static MockSidesTestingRule MockSidesRule => _mockSides;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void UseMockSides(MockSidesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.mockSides must be fewest or chosen.");
        _mockSides = rule;
    }

    public static string MockSidesStartLine(MockSidesTestingRule rule) => rule == MockSidesTestingRule.Chosen
        ? "Mock sides: chosen (the Clerk's Mock Battle: the 0805 side byte is the joiner's team, the first " +
          "free slot of it; a full side is refused with 0xFFFF107E (0x7007A), a side above 1 with 0xFFFF1079; the creator, Melee, " +
          "Quick Melee, the Arena and 0821 keep their way)"
        : "Mock sides: fewest (a Mock Battle 0805 side byte other than 0 is refused with 0xFFFF1079; a joiner takes the team with " +
          "fewer players, team 1 on a tie)";

    /// <summary>
    /// An 0805 of the Clerk's Mock Battle under <see cref="MockSidesTestingRule.Chosen"/>; never Melee, Quick Melee or the Arena.
    /// </summary>
    private static bool MockSidesChosen(PvpKind kind) => kind == PvpKind.Mock && (UniversalMockBattles || _mockSides == MockSidesTestingRule.Chosen);

    /// <summary>
    /// The side byte of a Mock Battle 0805 under <see cref="MockSidesTestingRule.Chosen"/>: 0 or 1 is the team, and the byte is taken out
    /// of the entry check (which wants 0).
    /// </summary>
    private static int? MockSideOf(PvpKind kind, ref byte side)
    {
        if (!MockSidesChosen(kind) || side > 1)
            return null;
        int chosen = side;
        side = 0;
        return chosen;
    }

    /// <summary>A Mock Battle join refused because the chosen team holds four players: 0xFFFF107E, 0x7007A.</summary>
    private static bool MockSideFull(int? side, string refusal) => side is not null && refusal == RoomFullRefusal;

    private static GameProtocolResult RefuseMockSide(GameSessionContext session, int sequence, int roomId, int? side)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Arena 0x{ArenaWireCodec.JoinRequest:X4} refused (0xFFFF107E): room " +
            $"0x{roomId:X8}: side {side} chosen, team {side} is full.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ArenaWireCodec.JoinRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(TeamFull);
        return GameProtocolResult.One(writer.ToArray());
    }

    private static void LogMockSide(GameSessionContext session, PvpKind kind, ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member,
        int? side) =>
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0805 room 0x{room.Id:X8}: side {side} chosen, team {member.Team} " +
            $"slot {member.Slot}; entering the room.");
}
