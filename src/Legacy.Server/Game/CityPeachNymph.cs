using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Peach Nymph's Teleport.</summary>
public static class CityPeachNymph
{
    public const ushort Teleport = CityNpcMenus.Teleport;
    public const byte PeachGardenForce = 30;
    public const string PeachGardenArrival = "peach-garden-central-plaza";

    private sealed record Offer(WorldSnapshot World, int Account, int Character, int Scene, int Nymph, byte[] Destinations);

    private static readonly ConditionalWeakTable<GameSessionContext, Offer> Offers = new();

    public static bool IsPeachGarden(int sceneKey) => ((sceneKey >> 8) & 0xFF) == PeachGardenForce;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (CityTeleport.TryLogin(session, packet, out result) || CityTeleport.TryHeartbeat(session, packet, out result))
            return true;
        if (packet.Length < 13 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != Teleport)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (opcode == (ushort)GameOpcode.SceneTaskData && packet.Length == 13)
        {
            if (!CityMarketServices.IsOpenRow(session, world, target, Teleport, CityNpcRoster.PeachNymphRole))
                return false;
            var character = repository.GetCharacter(session.AccountId, session.CharacterId);
            // testing.progression retail, scenario 10: the forces 5, 7 (Sun Ce, Wu) and 9.
            if (Legacy.Server.Game.Scenario.ScenarioTen.Active) { if (character is null || !Legacy.Server.Game.Scenario.ScenarioTen.TeleportForce(character.Force)) return false; } else
            if (character is null || ForceCity.PrefixFor(character.Force) is null && character.Force != 2)
                return false;
            var destination = IsPeachGarden(session.CurrentSceneKey) ? character.Force : PeachGardenForce;
            // testing.progression retail: below Lt.
            if (Legacy.Server.Configuration.ProgressionRules.Retail && destination == PeachGardenForce && Legacy.Server.Game.Scenario.RetailPeachNymph.Below(repository, session)) { Offers.Remove(session); result = GameProtocolResult.One(Legacy.Server.Game.Scenario.RetailPeachNymph.BuildRefused(sequence, destination)); ConsoleLog.Info($"Game[{session.ConnectionId}] Peach Nymph 0x{target:X8} (retail): below Lt. Colonel, the Peach Garden row not enabled (reason {Legacy.Server.Game.Scenario.RetailPeachNymph.RankReason})."); return true; }
            var destinations = new List<byte> { destination };
            if (!Legacy.Server.Configuration.ProgressionRules.Retail && !Legacy.Server.Game.Scenario.ScenarioTen.Active)
            {
                var current = (session.CurrentSceneKey >> 8) & 255;
                if (destination != PeachGardenForce) destinations[0] = CityForceRecords.CampOf(character.Force);
                for (byte camp = 1; camp <= 3; camp++)
                    if (camp != current && !destinations.Contains(camp) &&
                        world.TryGetScene(ForceCity.Resolve("west-plaza", camp), out var west) && ((west.Key >> 8) & 255) == camp)
                        destinations.Add(camp);
            }
            var offered = destinations.ToArray();
            Offers.AddOrUpdate(session, new Offer(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, offered));
            result = GameProtocolResult.One(BuildDestinations(sequence, offered));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Peach Nymph 0x{target:X8}: Teleport list, destination {destination}.");
            return true;
        }
        if (opcode != (ushort)GameOpcode.SceneTaskAction || packet.Length != 16 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != 1 || !Offers.TryGetValue(session, out var offer))
            return false;
        if (!ReferenceEquals(offer.World, world) || offer.Account != session.AccountId || offer.Character != session.CharacterId ||
            offer.Scene != session.CurrentSceneKey || offer.Nymph != target || !offer.Destinations.Contains(packet[15]) || session.PendingSceneKey != 0)
            return false;
        Offers.Remove(session);
        var who = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (who is null || !TryDestination(world, who.Force, packet[15], out var scene, out var spawn))
            return false;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        if (!CityTeleport.TryArm(session, world, scene, spawn, out var reconnect, sequence))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Peach Nymph 0x{target:X8}: Teleport to {scene.Id} refused, no Game endpoint or login token.");
            result = GameProtocolResult.One(BuildTeleportResult(sequence));
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Peach Nymph 0x{target:X8}: Teleport to {scene.Id} ({spawn.X}, {spawn.Z}), server move.");
        result = GameProtocolResult.One(reconnect);
        return true;
    }

    public static bool TryDestination(WorldSnapshot world, byte force, byte destination, out Scene scene, out SceneSpawn spawn)
    {
        ArgumentNullException.ThrowIfNull(world);
        spawn = null!;
        if (destination == PeachGardenForce)
        {
            if (!world.TryGetScene(PeachGardenArrival, out scene)) return false;
            spawn = scene.Spawn;
            return true;
        }
        if (!world.TryGetScene(ForceCity.Resolve("west-plaza", destination is >= 1 and <= 3 ? destination : force), out scene)) return false;
        spawn = CityArrivals.TryGet(scene.Key, ArrivalDoor.Quarters, out var arrival) ? CityArrivals.SpawnOf(arrival) : scene.Spawn;
        return true;
    }

    public static byte[] BuildDestinations(int sequence, params byte[] destinations)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(Teleport);
        writer.WriteByte((byte)destinations.Length);
        foreach (var destination in destinations)
        {
            writer.WriteByte(destination);
            writer.WriteByte(0);
            writer.WriteByte(1);
            writer.WriteUInt32(0);
        }
        writer.WriteBytes(new byte[30 * 5]);
        return writer.ToArray();
    }

    /// <summary>0A03 401 with result 0: u8, four address bytes and u16 port, all zero (the task ends).</summary>
    public static byte[] BuildTeleportResult(int sequence)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(Teleport);
        writer.WriteBytes(new byte[7]);
        return writer.ToArray();
    }
}
