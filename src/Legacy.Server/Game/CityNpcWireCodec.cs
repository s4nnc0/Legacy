using System.Buffers.Binary;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Wire records for class-01 entities, independent of script-owned class-02 actors.</summary>
public static class CityNpcWireCodec
{
    public static byte[] BuildSpawn(int entityId)
    {
        ValidateEntity(entityId);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(0x680F);
        writer.WriteInt32(entityId);
        return writer.ToArray();
    }

    public static byte[] BuildIdentity(
        int sequence, int entityId, byte force, ushort identityCode, uint nameDelta,
        ushort roleCode, byte nameVariant = 0)
    {
        ValidateEntity(entityId);
        if (nameDelta > ushort.MaxValue - 0x8C)
            throw new ArgumentOutOfRangeException(nameof(nameDelta));
        var writer = Begin(GameOpcode.EntityInfo, sequence, entityId);
        writer.WriteByte(force);
        writer.WriteUInt16(identityCode);
        writer.WriteUInt32(nameDelta);
        writer.WriteUInt16(roleCode);
        writer.WriteByte(nameVariant);
        return writer.ToArray();
    }

    public static byte[] BuildAppearance(GameOpcode opcode, int sequence, int entityId, ushort modelId)
    {
        ValidateEntity(entityId);
        if (opcode is not (GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        if (modelId is < 2 or 0xA9 or >= 0xD7)
            throw new ArgumentOutOfRangeException(nameof(modelId));
        var writer = Begin(opcode, sequence, entityId);
        var look = new byte[31];
        BinaryPrimitives.WriteUInt16BigEndian(look.AsSpan(19), modelId);
        writer.WriteUInt16((ushort)look.Length);
        writer.WriteBytes(look);
        return writer.ToArray();
    }

    public static byte[] BuildPosition(int sequence, int entityId, SceneSpawn position)
    {
        ValidateEntity(entityId);
        ArgumentNullException.ThrowIfNull(position);
        var writer = Begin(GameOpcode.EntityPosition, sequence, entityId);
        WritePosition(writer, position);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int entityId)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(entityId);
        return writer;
    }

    private static void WritePosition(NetworkPacketWriter writer, SceneSpawn position)
    {
        writer.WriteInt16(position.X);
        writer.WriteInt16(position.Z);
        writer.WriteByte(position.Height);
        writer.WriteByte(position.Heading);
    }

    private static void ValidateEntity(int entityId)
    {
        if ((entityId & unchecked((int)0xFF000000)) != 0x01000000 ||
            (entityId & 0x00FFFFFF) == 0)
            throw new ArgumentOutOfRangeException(nameof(entityId));
    }
}
