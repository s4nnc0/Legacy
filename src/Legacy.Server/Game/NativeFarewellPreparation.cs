using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Supplies the entity parameter used by the native task-312 script before the panel receives its initial data.</summary>
public static class NativeFarewellPreparation
{
    public const int EmptySelector = 90102;

    public static bool TryPrepare(
        GameSessionContext session,
        ReadOnlySpan<byte> request,
        GameProtocolResult response,
        out GameProtocolResult prepared)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        prepared = response;
        if (request.Length != 13 ||
            BinaryPrimitives.ReadUInt16BigEndian(request) != (ushort)GameOpcode.SceneTaskData ||
            BinaryPrimitives.ReadUInt16BigEndian(request[6..]) != 312 ||
            session.AccountId <= 0 || session.CharacterId <= 0 ||
            session.PendingSceneKey != 0 || session.Mounted ||
            session.OutstandingClientScript.HasValue ||
            !LieutenantHouse.IsHouse(session.CurrentSceneKey))
            return false;

        var entityId = BinaryPrimitives.ReadInt32BigEndian(request[9..]);
        if (!session.Lieutenants.IsSayingFarewell(entityId) ||
            !session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey) ||
            response.Frames.Count != 1)
            return false;

        var frame = response.Frames[0];
        if (frame.Delay != TimeSpan.Zero || frame.Packets.Count != 1)
            return false;
        var answer = frame.Packets[0];
        if (answer.Length < 13 ||
            BinaryPrimitives.ReadUInt16BigEndian(answer) != (ushort)GameOpcode.SceneTaskData ||
            !answer.AsSpan(2, 4).SequenceEqual(request.Slice(2, 4)) ||
            BinaryPrimitives.ReadInt32BigEndian(answer.AsSpan(6)) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(10)) != 312)
            return false;

        prepared = new GameProtocolResult([
            frame with { Packets = [BuildParameterSeed(entityId), answer] }
        ]);
        Console.WriteLine($"[native-farewell] Game[{session.ConnectionId}] seed 7604/{EmptySelector}, " +
            $"entity 0x{entityId:X8}, native animation 9010; panel reply preserved.");
        return true;
    }

    public static byte[] BuildParameterSeed(int entityId)
    {
        if ((uint)entityId < 0x03000000 || (uint)entityId > 0x03000007)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var block = ClientScriptArguments.BuildEntity(0, entityId);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.RunStaticNpcScripts);
        writer.WriteInt32(EmptySelector);
        writer.WriteUInt16(checked((ushort)block.Length));
        writer.WriteBytes(block);
        return writer.ToArray();
    }
}
