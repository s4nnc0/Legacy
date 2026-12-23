using System.Buffers.Binary;
using System.Net;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public sealed record BattlePresentation
{
    public BattlePresentation(IPAddress address, ushort port)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || port == 0)
            throw new ArgumentOutOfRangeException(nameof(port));
        Address = address;
        Port = port;
    }

    public IPAddress Address { get; }
    public ushort Port { get; }
}

public static class FirstBattleWireCodec
{
    public const ushort WorkflowTaskId = 69;
    public const byte InteractionMode = 2;
    public const ushort TaskId = 573;
    public const int InstructorEntityId = 0x0200002D;
    public const int InstructorSceneKey = 0x00030202;
    public const int DialogueSelector = 5730205;
    public const int PreparationSceneKey = 0x0003021A;
    public const int RoomId = 1;
    public const int LaunchDelaySeconds = 10;
    public const int HandoffLifetimeSeconds = 60;
    public const ushort StarterWeaponCatalogId =
        CharacterDefaults.FirstBattleStarterWeaponCatalogId;

    public const int LegacyConfigurationLength = 207;
    public const int LegacySelectedTaskOffset = 50;
    public const byte OptionalFinalizeMarker = 5;

    private static readonly byte[] LegacyConfiguration = Convert.FromHexString(
        "0000000001000103010101000001000000B4000000B400000000000000000000000000000000000000000000FD2000000000023D000000000FFF040403000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000FF00");

    public static bool IsAcceptedConfiguration(ReadOnlySpan<byte> configuration)
    {
        if (configuration.Length != LegacyConfigurationLength ||
            !configuration.SequenceEqual(LegacyConfiguration))
            return false;
        return BinaryPrimitives.ReadUInt16BigEndian(
            configuration[LegacySelectedTaskOffset..]) == TaskId;
    }

    internal static byte[] CopyClientConfiguration()
        => LegacyConfiguration.ToArray();

    public static byte[] BuildTaskList(int requestId)
    {
        var writer = Begin(GameOpcode.TutorialBattleList, requestId);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(1);
        writer.WriteUInt16(TaskId);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(3);
        writer.WriteByte(8);
        writer.WriteUInt16(0);
        writer.WriteByte(byte.MaxValue);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildAccept(int requestId, int handle)
    {
        var writer = Begin(GameOpcode.TutorialBattleAccept, requestId);
        writer.WriteInt32(0);
        writer.WriteInt32(handle);
        return writer.ToArray();
    }

    public static byte[] BuildFinalize(int requestId)
    {
        var writer = Begin(GameOpcode.TutorialBattleFinalize, requestId);
        writer.WriteInt32(1);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int requestId)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(requestId);
        return writer;
    }
}
