using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class NpcServiceWireCodec
{
    public const ushort TailorTask = 321;
    public const ushort LockWeaponsTask = 322;
    public const ushort MerchantTask = 353;
    public const ushort GuildSecretaryTask = 438;
    public const byte InteractionMode = 2;
    public const int TailorEmptyBlobLength = 5 * (1 + 90 * 8) + 9;

    public static bool IsSupportedTask(ushort task)
        => task is TailorTask or LockWeaponsTask or MerchantTask or GuildSecretaryTask;

    public static byte[] BuildEmptyCatalog(int sequence, ushort task)
    {
        var writer = Begin(GameOpcode.SceneTaskData, sequence, task, 0);
        switch (task)
        {
            case TailorTask:
                writer.WriteUInt16(TailorEmptyBlobLength);
                if (GearSlots.Active) writer.WriteBytes(GearSlots.TailorRepairBlob()); else
                writer.WriteBytes(new byte[TailorEmptyBlobLength]);
                break;
            case MerchantTask:
                writer.WriteUInt32(0);
                writer.WriteUInt16(0);
                break;
            case GuildSecretaryTask:
                writer.WriteUInt32(0);
                writer.WriteUInt32(0);
                writer.WriteByte(0);
                writer.WriteUInt32(0);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(task));
        }
        return writer.ToArray();
    }

    public static byte[] BuildLockWeaponRoster(int sequence, IReadOnlyList<ArmoryRosterEntry> entries)
    {
        var packet = ArmoryWireCodec.BuildRoster(sequence, entries).Packet;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), LockWeaponsTask);
        packet[12] = InteractionMode;
        return packet;
    }

    public static byte[] BuildFailure(GameOpcode opcode, int sequence, ushort task)
    {
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        return Begin(opcode, sequence, task, -1).ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, ushort task, int result)
    {
        if (!IsSupportedTask(task)) throw new ArgumentOutOfRangeException(nameof(task));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(task);
        return writer;
    }
}
