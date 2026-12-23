using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// The Melee Receptionist's Quick Melee (task 333, <see cref="QuickMeleeWireCodec"/>): the way a player enters a Melee that another player
/// created.
/// </summary>
public static partial class ArenaProtocol
{
    public const ushort ObserveRequest = 0x0821;

    private static bool TryQuickMelee(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ushort opcode, int sequence, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (opcode == QuickMeleeWireCodec.FindRequest && packet.Length == 7)
            return QuickFind(session, world, sequence, packet[6], out result);
        if (packet.Length < ArenaWireCodec.RequestEnvelopeLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != CityNpcMenus.QuickMelee)
            return false;
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        return opcode switch
        {
            QuickMeleeWireCodec.TypesRequest when packet.Length == 13 =>
                QuickTypes(session, world, repository, sequence, mode, target, out result),
            QuickMeleeWireCodec.CreateRequest when packet.Length == 14 =>
                QuickCreate(session, world, sequence, mode, target, packet[13], out result),
            ConfrontWireCodec.EntryRequest when packet.Length == 13 =>
                QuickList(session, world, sequence, mode, target, out result),
            ArenaWireCodec.JoinRequest when packet.Length == 18 =>
                Join(session, world, repository, PvpKind.Melee, sequence, mode, target,
                    BinaryPrimitives.ReadInt32BigEndian(packet[13..]), packet[17], out result),
            _ => false,
        };
    }

    /// <summary>0817 of the open Melee Receptionist menu: the six Select Melee rows.</summary>
    private static bool QuickTypes(GameSessionContext session, WorldSnapshot world, IGameRepository repository, int sequence,
        byte mode, int target, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        // testing.scenarioPvpEntries: the row opens after the First Battle of this character (Game.Scenario.ScenarioPvpEntries).
        if (Scenario.ScenarioPvpEntries.Rule != Configuration.ScenarioPvpEntriesTestingRule.Closed) { if (Scenario.ScenarioPvpEntries.Closes(CityNpcMenus.QuickMelee, repository, session)) return false; } else
        if (Scenario.ScenarioClosedEntries.Closes(CityNpcMenus.QuickMelee)) return false;
        if (session.PendingSceneKey != 0 || !CityNpcMenus.TryGetOpen(session, out var menu) ||
            !ReferenceEquals(menu.World, world) || menu.Account != session.AccountId ||
            menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            menu.EntityId != target || !menu.Rows.Contains(CityNpcMenus.QuickMelee))
            return false;
        var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        var spawn = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
        Entries.AddOrUpdate(session, new Entry(world, session.AccountId, session.CharacterId, session.CurrentSceneKey,
            target, mode, spawn, PvpKind.Melee)
        {
            Force = force,
            Offered = ConfrontWireCodec.MeleeRows(CampaignEntry.World, force),
            Phase = Phase.Listed,
            Quick = true,
        });
        // testing.scenarioPvpWorld: a scenario 10 character is offered the other two of the Forces 5 / 7 / 9
        // (Game.Scenario.ScenarioPvpWorld).
        if (Scenario.ScenarioPvpWorld.Active && Entries.TryGetValue(session, out var scenarioEntry))
            scenarioEntry.Offered = ConfrontWireCodec.MeleeRows(Scenario.ScenarioPvpWorld.World, force);
        var rooms = ArenaRoomRegistry.Snapshot(room => QuickVisible(room, force));
        var recruiting = (ushort)Math.Min(rooms.Count(room => room.Phase == ArenaRoomRegistry.RoomPhase.Open), ushort.MaxValue);
        var battles = (ushort)Math.Min(rooms.Count - recruiting, ushort.MaxValue);
        var entries = Enumerable.Range(0, QuickMeleeWireCodec.TypeCount).Select(type =>
            type is QuickMeleeWireCodec.Confront or QuickMeleeWireCodec.All
                ? new QuickMeleeWireCodec.TypeEntry((byte)type, battles, recruiting)
                : new QuickMeleeWireCodec.TypeEntry((byte)type, 0, 0)).ToArray();
        if (MeleeObjectives.Active) entries = QuickEntries(rooms);
        result = GameProtocolResult.One(QuickMeleeWireCodec.BuildTypes(sequence, entries));
        if (MeleeObjectives.Active) LogQuickTypes(session, target, mode, force, entries); else
        ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0817 of 0x{target:X8} (mode {mode}) for Force {force}: " +
            $"Confront and All {battles} battle(s), {recruiting} recruiting; the other types none.");
        return true;
    }

    /// <summary>0818: the room of a chosen Confront (or All) the player's Force can still enter.</summary>
    private static bool QuickFind(GameSessionContext session, WorldSnapshot world, int sequence, byte type,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Entries.TryGetValue(session, out var entry) || !entry.Quick || !ReferenceEquals(entry.World, world) ||
            entry.Account != session.AccountId || entry.Character != session.CharacterId ||
            entry.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            entry.Phase is not (Phase.Listed or Phase.Selected))
            return false;
        var room = type is QuickMeleeWireCodec.Confront or QuickMeleeWireCodec.All
            ? ArenaRoomRegistry.Snapshot(candidate => candidate.Phase == ArenaRoomRegistry.RoomPhase.Open &&
                    QuickVisible(candidate, entry.Force) && HasPlace(candidate, entry.Force))
                .OrderByDescending(candidate => candidate.Members().Count).ThenBy(candidate => candidate.Id).FirstOrDefault()
            : null;
        if (MeleeObjectives.Active) room = QuickRoom(type, entry.Force);
        entry.Phase = Phase.Selected;
        entry.Room = room?.Id ?? 0;
        result = GameProtocolResult.One(QuickMeleeWireCodec.BuildFound(sequence, type, entry.Room));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0818 type {type} for Force {entry.Force}: " +
            (room is null ? "no room (the client offers to create one, 0x70442)." :
                $"room 0x{room.Id:X8} (Force {room.OwnForce} against {room.EnemyForce}, {room.Members().Count} player(s)); " +
                "the client joins it with 0805."));
        return true;
    }

    /// <summary>0819 (Yes to 0x70442).</summary>
    private static bool QuickCreate(GameSessionContext session, WorldSnapshot world, int sequence, byte mode, int target,
        byte type, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Entries.TryGetValue(session, out var entry) || !entry.Quick || !ReferenceEquals(entry.World, world) ||
            entry.Account != session.AccountId || entry.Character != session.CharacterId ||
            entry.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 || entry.Target != target ||
            entry.Mode != mode || entry.Phase is not (Phase.Listed or Phase.Selected))
            return false;
        var map = PvpKind.Melee.Maps[0];
        if (MeleeMaps.Wide) map = MeleeMaps.Pick(PvpKind.Melee, fieldOnly: true);
        if (entry.Offered.Count == 0 || !HasPlayerLayout(map))
        {
            result = Refuse(session, QuickMeleeWireCodec.CreateRequest, sequence,
                entry.Offered.Count == 0 ? $"no other Force than {entry.Force} in the world" : $"map {map} has no Confront player layout loaded");
            return true;
        }
        var (battlefield, enemy) = entry.Offered[0];
        if (Scenario.ScenarioPvpWorld.Active && ScenarioPvpWorldCampRefusal(entry.Force, enemy) is { } campRefusal)
        {
            result = Refuse(session, QuickMeleeWireCodec.CreateRequest, sequence, campRefusal);
            return true;
        }
        var request = QuickMeleeWireCodec.BuildRequestConfiguration(entry.Force, enemy, battlefield, map);
        request[ArenaWireCodec.RetreatPowerupOffset] = ArenaWireCodec.RetreatPowerupRemain;
        if (MeleeObjectives.Active) request = MeleeObjectives.QuickRequest(request, type);
        if (LobbyJudgment.Active) request = LobbyJudgment.QuickRequest(request);
        if (MeleeMaps.Wide) request = MeleeMaps.HiddenRequest(request);
        ArenaWireCodec.TryReadSettings(request, out var settings);
        var room = ArenaRoomRegistry.Create(session, world,
            ArenaWireCodec.BuildConfiguration(request, PvpKind.Melee.RoomMode, map, PvpKind.Melee.TimeLimitSeconds), settings,
            entry.Scene, entry.Spawn);
        if (MeleeMaps.Wide) ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0819: map {map} {MeleeMaps.NameOf(map)} of [{string.Join(", ", MeleeMaps.For(PvpKind.Melee))}] for the room, wire 111 = {room.Configuration[MeleeMaps.RandomOffset]} (the room shows ? and ??:?? until the battle).");
        entry.Phase = Phase.Created;
        entry.Room = room.Id;
        result = GameProtocolResult.One(QuickMeleeWireCodec.BuildCreated(sequence, room.Id));
        if (MeleeObjectives.Active && MeleeObjectives.QuickObjective(type) is { } quickObjective)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0819 type {type}: room 0x{room.Id:X8} created, Force " +
                $"{entry.Force} against {enemy} on battlefield {battlefield}, map {map}, {MeleeObjectives.NameOf(quickObjective)} " +
                $"(wire 112 = {room.Configuration[ArenaWireCodec.VictoryConditionOffset]}, Judgment " +
                $"{room.Configuration[ArenaWireCodec.JudgmentOffset]}); answered with the 0803 result."); else
        ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0819 type {type}: room 0x{room.Id:X8} created, Force " +
            $"{entry.Force} against {enemy} on battlefield {battlefield}, map {map}, Confront; answered with the 0803 result.");
        return true;
    }

    /// <summary>0801 of task 333 (No to 0x70442, or 0x2EE9 of the Select Melee panel): the Receptionist's full Melee list.</summary>
    private static bool QuickList(GameSessionContext session, WorldSnapshot world, int sequence, byte mode, int target,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Entries.TryGetValue(session, out var entry) || !entry.Quick || !ReferenceEquals(entry.World, world) ||
            entry.Account != session.AccountId || entry.Character != session.CharacterId || entry.Target != target ||
            entry.Mode != mode)
            return false;
        Entries.Remove(session);
        result = Refuse(session, ConfrontWireCodec.EntryRequest, sequence, "the Melee Receptionist's full Melee list is not provided");
        return true;
    }

    /// <summary>0821 (Observe in the Marshal's or the Clerk's Select Deployment): envelope, u32 room id, u8.</summary>
    private static bool Observe(GameSessionContext session, PvpKind kind, int sequence, int roomId, out GameProtocolResult result)
    {
        Entries.Remove(session);
        result = Refuse(session, ConfrontWireCodec.EntryRequest, sequence,
            $"{kind.Name} Observe (0821) of room 0x{roomId:X8}: spectators are not provided; the Melee Receptionist's Quick Melee enters it");
        return true;
    }

    /// <summary>A Melee room the Force is one of the two sides of.</summary>
    private static bool QuickVisible(ArenaRoomRegistry.Room room, byte force) =>
        room.Mode == PvpKind.Melee.RoomMode && force != 0 && (room.OwnForce == force || room.EnemyForce == force);

    /// <summary>A free slot on the team of the Force (team 0 the creator's Force, team 1 the enemy's).</summary>
    private static bool HasPlace(ArenaRoomRegistry.Room room, byte force)
    {
        var team = room.OwnForce == force ? 0 : 1;
        return room.Members().Count(member => member.Team == team) < ArenaWireCodec.TeamCapacity;
    }
}
