using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class GardenShedWireCodec
{
    public const string SceneId = "garden";
    public const ushort TaskId = 442;
    public const int Target = 0x03000000;
    public const byte InteractionMode = 3;
    public const int RequestLength = 13;
    public const int CancelRequestLength = 9;
    public const int SuccessLength = 11;
    public const int FailureLength = 10;

    public static byte[] BuildOpenSuccess(int sequence)
    {
        var writer = Begin(GameOpcode.GardenShedOpen, sequence, 0);
        writer.WriteByte(0);
        return RequireLength(writer, SuccessLength);
    }

    public static byte[] BuildOpenFailure(int sequence)
        => RequireLength(Begin(GameOpcode.GardenShedOpen, sequence, -1), FailureLength);

    public static byte[] BuildInitializeSuccess(int sequence)
    {
        var writer = Begin(GameOpcode.GardenShedInitialize, sequence, 0);
        // Initial entry and later reactivation both consume a count followed by (u16,u8) rows.
        writer.WriteByte(0);
        return RequireLength(writer, SuccessLength);
    }

    public static byte[] BuildInitializeFailure(int sequence)
        => RequireLength(Begin(GameOpcode.GardenShedInitialize, sequence, -1), FailureLength);

    public static byte[] BuildManagementEntryEvent()
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneCacheReady);
        writer.WriteInt32(0);
        writer.WriteByte(11);
        return RequireLength(writer, 7);
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int status)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(status);
        return writer;
    }

    private static byte[] RequireLength(NetworkPacketWriter writer, int expectedLength)
    {
        var packet = writer.ToArray();
        if (packet.Length != expectedLength)
            throw new InvalidOperationException("Garden Shed response has an invalid wire length.");
        return packet;
    }
}
