using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The Force the client reads for the player from the 03:01 character record and the player's 03:0F identity.</summary>
public static class CityForceRecords
{
    public const int ServerTypeOffset = 27;
    public const int IdentityForceOffset = 14;
    public const byte PeachGardenServerType = 30;

    /// <summary>
    /// The camp (server type) of a World Selection Force: the Force texts 0x1EFFC2 + n name 1 and 13 "Wei", 2 "Wu", 3 "Shu"; scenario 9
    /// offers 13 Cao Pi, 2 Sun Quan and 3 Liu Bei.
    /// </summary>
    // testing.progression retail, scenario 10: 5 -> 1, 7 -> 2, 9 -> 3 (Game.Scenario.ScenarioTen.CampOf).
    public static byte CampOf(byte force) => Legacy.Server.Game.Scenario.ScenarioTen.Active && Legacy.Server.Game.Scenario.ScenarioTen.CampOf(force) != 0 ? Legacy.Server.Game.Scenario.ScenarioTen.CampOf(force) : CampOfForce(force);

    private static byte CampOfForce(byte force) => force switch
    {
        13 => 1,
        >= 1 and <= 3 => force,
        _ => 0,
    };

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        IGameRepository repository)
    {
        if (request.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode is not (GameOpcode.RoomState or GameOpcode.EntityInfo))
            return response;
        var force = CampOf(repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0);
        if (force == 0)
            return response;
        var sequence = request.Slice(2, 4);
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                if (packet.Length < 10 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)opcode || !packet.AsSpan(2, 4).SequenceEqual(sequence))
                    continue;
                int offset;
                byte value;
                if (opcode == GameOpcode.RoomState)
                {
                    offset = ServerTypeOffset;
                    value = CityPeachNymph.IsPeachGarden(session.CurrentSceneKey) ? PeachGardenServerType : session.VisitCamp is >= 1 and <= 3 ? session.VisitCamp : force;
                }
                else
                {
                    if (packet.Length <= IdentityForceOffset || BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(6)) < 0 ||
                        BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(10)) != GameWireCodec.PlayerEntityId)
                        continue;
                    offset = IdentityForceOffset;
                    value = force;
                }
                if (packet.Length <= offset || packet[offset] == value)
                    return response;
                var patched = packet.ToArray();
                patched[offset] = value;
                ConsoleLog.Info($"Game[{session.ConnectionId}] 0x{(ushort)opcode:X4}: force byte {packet[offset]} -> {value} at wire offset {offset}.");
                var packets = frame.Packets.ToArray();
                packets[p] = patched;
                var frames = response.Frames.ToArray();
                frames[f] = frame with { Packets = packets };
                return new(frames);
            }
        }
        return response;
    }
}
