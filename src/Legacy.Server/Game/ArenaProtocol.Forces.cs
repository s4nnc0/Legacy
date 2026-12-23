using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The Arena between Forces (<see cref="ArenaForcesTestingRule"/>).</summary>
public static partial class ArenaProtocol
{
    private static volatile ArenaForcesTestingRule _arenaForces = ArenaForcesTestingRule.Any;

    /// <summary>Which Forces meet in the Arena (testing.arenaForces).</summary>
    public static ArenaForcesTestingRule ArenaForcesRule => _arenaForces;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void UseArenaForces(ArenaForcesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.arenaForces must be any or opposing.");
        _arenaForces = rule;
    }

    public static string ArenaForcesStartLine(ArenaForcesTestingRule rule) => rule == ArenaForcesTestingRule.Opposing
        ? "Arena Forces: opposing (one row per other Force of the world, row +6 the enemy; a room is the creator's Force against " +
          "the row's; it is listed to its two Forces only; a joiner takes the team of its own Force, a third Force is refused)"
        : "Arena Forces: any (one row with the viewer's own Force; every open Arena room is listed; a joiner takes the team " +
          "with fewer players)";

    /// <summary>The Sergeant's Arena under <see cref="ArenaForcesTestingRule.Opposing"/>; never Melee, Quick Melee or Mock.</summary>
    private static bool OpposingArena(PvpKind kind) => kind.IsArena && _arenaForces == ArenaForcesTestingRule.Opposing;

    /// <summary>1C02: one row per other Force of the world, with the open Arena rooms of that pair and their players at +0 / +2.</summary>
    private static bool ArenaOpposingBattlefields(GameSessionContext session, PvpKind kind, Entry entry, byte force, int sequence,
        ushort request, out GameProtocolResult result)
    {
        if (Scenario.ScenarioPvpWorld.Active) entry.Offered = force == 0 ? [] :
            ConfrontWireCodec.MeleeRows(Scenario.ScenarioPvpWorld.World, force).Select(offer => (kind.Row, offer.Enemy)).ToArray(); else
        entry.Offered = force == 0 ? [] :
            ConfrontWireCodec.MeleeRows(CampaignEntry.World, force).Select(offer => (kind.Row, offer.Enemy)).ToArray();
        if (entry.Offered.Count == 0)
        {
            result = Refuse(session, request, sequence, $"no other Force than {force} in the world (Arena Forces opposing)");
            return true;
        }
        var counts = ArenaOpposingCounts(entry.Offered, force);
        var rows = entry.Offered.Select((offer, index) => ArenaWireCodec.ArenaRow(offer.Enemy, counts[index].Rooms, counts[index].Players))
            .ToArray();
        if (ArenaMapsWide) rows = [.. rows.Select(row => row with { Maps = ArenaMapsOffered() })];
        result = GameProtocolResult.One(ArenaWireCodec.BuildBattlefields(sequence, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} battlefields (0x{request:X4}) for Force {force}: " +
            string.Join(", ", entry.Offered.Select((offer, index) =>
                $"against Force {offer.Enemy} ({counts[index].Rooms} room(s), {counts[index].Players} player(s))")) +
            $"; maps [{string.Join(", ", kind.Maps)}].");
        if (ArenaMapsWide) ArenaMapsLog(session, "battlefields (opposing)");
        return true;
    }

    /// <summary>The open Arena rooms of each offered pair and their players (legacy: one prune per row).</summary>
    private static IReadOnlyList<(ushort Rooms, ushort Players)> ArenaOpposingCounts(
        IReadOnlyList<(byte Battlefield, byte Enemy)> offered, byte force)
    {
        if (ArenaRoomRegistry.RoomPages != RoomPagesTestingRule.Indexed)
            return offered.Select(offer =>
                ArenaRoomRegistry.Members(ArenaRoomRegistry.OpenRoomIds(room => ArenaOpposingPair(room, force, offer.Enemy))))
                .ToArray();
        return ArenaRoomRegistry.OpenMembers(offered
            .Select(offer => (Func<ArenaRoomRegistry.Room, bool>)(room => ArenaOpposingPair(room, force, offer.Enemy))).ToArray());
    }

    /// <summary>An Arena room of these two Forces, either one first.</summary>
    private static bool ArenaOpposingPair(ArenaRoomRegistry.Room room, byte force, byte enemy) =>
        room.Mode == PvpKind.Arena.RoomMode &&
        (room.OwnForce == force && room.EnemyForce == enemy || room.OwnForce == enemy && room.EnemyForce == force);

    /// <summary>An Arena room one of whose Forces is the viewer's.</summary>
    private static bool ArenaOpposingVisible(ArenaRoomRegistry.Room room, byte force) =>
        room.Mode == PvpKind.Arena.RoomMode && force != 0 && (room.OwnForce == force || room.EnemyForce == force);

    /// <summary>0807: the open Arena rooms of the viewer's Force, in the reply of every kind.</summary>
    private static bool ArenaOpposingRoomIds(GameSessionContext session, PvpKind kind, byte force, int sequence, ushort battlefield,
        byte listMode, out GameProtocolResult result)
    {
        var ids = ArenaRoomRegistry.OpenRoomIds(room => ArenaOpposingVisible(room, force));
        result = GameProtocolResult.One(ArenaWireCodec.BuildRoomIds(sequence, ids));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0807 (row 0x{battlefield:X2}, mode {listMode}): " +
            $"{ids.Count} open room(s) [{string.Join(", ", ids.Select(id => $"0x{id:X8}"))}] of Force {force} (Arena Forces opposing).");
        return true;
    }

    /// <summary>
    /// 0803 after the camp at wire 7 is read as the creator's World Force: wire 7 must be the creator's Force and wire 8 (the picked row's
    /// +6) one of the Forces its 1C02 offered.
    /// </summary>
    private static string? ArenaOpposingCreateRefusal(ArenaWireCodec.CreateSettings settings, Entry entry) =>
        entry.Force != 0 && settings.OwnForce == entry.Force && entry.Offered.Any(offer => offer.Enemy == settings.EnemyForce)
            ? null
            : $"Forces {settings.OwnForce}/{settings.EnemyForce} were not offered to Force {entry.Force} (Arena Forces opposing)";

    /// <summary>
    /// 0805 of a player not yet in the room: team 0 for the room's first Force, team 1 for its second, the first free slot of it; another
    /// Force, or none, is refused.
    /// </summary>
    private static bool ArenaOpposingTeam(GameSessionContext session, IGameRepository repository, int roomId, ref int? team,
        out string refusal)
    {
        refusal = "";
        if (!ArenaRoomRegistry.TryGet(roomId, out var room) ||
            room.Members().Any(item => item.ConnectionId == session.ConnectionId))
            return true;
        var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        var side = force == 0 ? -1 : force == room.OwnForce ? 0 : force == room.EnemyForce ? 1 : -1;
        if (side < 0)
        {
            refusal = $"room 0x{roomId:X8} is Force {room.OwnForce} against {room.EnemyForce}; Force {force} has no side in it " +
                "(Arena Forces opposing)";
            return false;
        }
        team = side;
        return true;
    }
}
