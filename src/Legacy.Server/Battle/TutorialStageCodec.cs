using System.Buffers.Binary;

namespace Legacy.Server.Battle;

public sealed record TutorialNpcSpawn(
    ushort ObjectId,
    ushort TemplateId,
    byte AuthoredX,
    byte AuthoredZ,
    byte Heading);

public static class TutorialStageCodec
{
    public const byte PlayerRole = 0;
    public const byte FirstHostileRole = 1;
    public const byte LastHostileRole = 33;
    public const ushort InitialHealth = 1600;
    public const int HostileCount = LastHostileRole - FirstHostileRole + 1;
    public const int StartupPacketCount = HostileCount + 5;

    /// <summary>The enemy unit captain of the authored stage.</summary>
    public const byte CaptainRole = LastHostileRole + 1;
    public const ushort CaptainObjectId = 297;
    public static readonly TutorialNpcSpawn Captain = new(CaptainObjectId, 30, 125, 115, 4);

    public const int PreviewKnockoutCeiling = HostileCount + 1;

    /// <summary>The authored spawn of a combat role, the captain included.</summary>
    public static TutorialNpcSpawn SpawnForRole(byte role) => role == CaptainRole
        ? Captain
        : role >= FirstHostileRole && role <= LastHostileRole
            ? HostileSpawnData[role - FirstHostileRole]
            : throw new ArgumentOutOfRangeException(nameof(role));

    private const byte EventLocalActorSpawn = 32;
    private const byte EventLocalActorAuthorization = 31;
    private const byte EventSimulationActivation = 43;
    private const byte EventHeartbeatAcknowledgement = 72;
    private const byte EventHealth = 37;
    private const byte EventDefeat = 7;
    private const byte EventKnockoutCount = 4;
    private const byte EventQuestCommand = 22;
    // Exact task573 object3 -> prototype230 -> participant slot0.
    public const ushort PlayerObjectId = 3;

    private static readonly TutorialNpcSpawn[] HostileSpawnData =
    [
        new(267, 181, 125, 105, 0),
        new(268, 182, 115, 135, 3),
        new(269, 183, 145, 135, 2),
        new(270, 181, 105, 145, 2),
        new(271, 182, 135, 135, 2),
        new(272, 183, 95, 115, 2),
        new(273, 181, 155, 115, 0),
        new(274, 182, 115, 115, 2),
        new(275, 181, 135, 115, 5),
        new(276, 182, 125, 115, 3),
        new(277, 183, 145, 155, 2),
        new(278, 182, 105, 155, 4),
        new(279, 181, 125, 155, 0),
        new(280, 182, 135, 125, 4),
        new(281, 181, 125, 95, 4),
        new(282, 183, 145, 115, 4),
        new(283, 182, 105, 95, 2),
        new(284, 183, 145, 145, 2),
        new(285, 181, 135, 95, 3),
        new(286, 181, 115, 95, 3),
        new(287, 181, 115, 155, 3),
        new(288, 181, 135, 155, 3),
        new(289, 181, 155, 155, 3),
        new(290, 181, 105, 135, 3),
        new(291, 181, 105, 115, 3),
        new(292, 181, 145, 105, 3),
        new(293, 181, 105, 105, 3),
        new(294, 181, 145, 95, 3),
        new(295, 181, 115, 125, 3),
        new(296, 181, 95, 155, 3),
        new(298, 181, 125, 135, 0),
        new(299, 181, 95, 125, 0),
        new(300, 181, 155, 125, 6)
    ];

    public static IReadOnlyList<TutorialNpcSpawn> Hostiles => HostileSpawnData;

    public static IReadOnlyList<byte[]> BuildStartup(int sequence, bool includeHostiles = true)
    {
        var packets = new List<byte[]>(StartupPacketCount)
        {
            BuildBodyless(BattleOpcode.WorldEventActivation)
        };
        packets.AddRange(BuildActorSetup(sequence, includeHostiles));
        packets.Add(BuildBodyless(BattleOpcode.StagePresentation));
        return packets;
    }

    public static IReadOnlyList<byte[]> BuildOpeningHandshake() =>
    [
        BuildBodyless(BattleOpcode.WorldEventActivation),
        BuildBodyless(BattleOpcode.StagePresentation)
    ];

    public static IReadOnlyList<byte[]> BuildActorSetup(int sequence, bool includeHostiles = true)
    {
        var packets = new List<byte[]>(StartupPacketCount - 2)
        {
            BuildLocalActorSpawn(sequence),
            BuildLocalActorAuthorization(sequence)
        };
        for (var index = 0; includeHostiles && index < HostileSpawnData.Length; index++)
        {
            packets.Add(BuildNpcSpawn(
                sequence,
                HostileSpawnData[index],
                checked((byte)(index + FirstHostileRole))));
        }
        // Authored object7/prototype256 is owned-companion slot0, not a generic tutorial NPC.
        packets.Add(BuildSimulationActivation(sequence));
        return packets;
    }

    public static byte[] BuildLocalActorSpawn(int sequence)
    {
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventLocalActorSpawn, 7);
        bits.Write(0, 5);
        bits.Write(PlayerObjectId, 10);
        bits.Write(1, 1);
        bits.Write(InitialHealth, 11);
        bits.Write(6250, 16);
        bits.Write(2048, 12);
        bits.Write(8250, 16);
        bits.Write(256, 9);
        bits.Write(0, 4);
        bits.Write(0, 8);
        bits.Write(50, 8);
        bits.Write(PlayerRole, 7);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 16);
    }

    public static byte[] BuildLocalActorAuthorization(int sequence)
    {
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventLocalActorAuthorization, 7);
        bits.Write(PlayerRole, 7);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 4);
    }

    public static byte[] BuildHeartbeatAcknowledgement(int sequence)
    {
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventHeartbeatAcknowledgement, 7);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 4);
    }

    public static byte[] BuildHealth(int sequence, byte role, ushort remainingHealth,
        byte maximumRole = LastHostileRole)
    {
        if (maximumRole >= 128 || role > maximumRole || remainingHealth > InitialHealth)
            throw new ArgumentOutOfRangeException(nameof(role));
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventHealth, 7);
        bits.Write(role, 7);
        bits.Write(remainingHealth, 11);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 4);
    }

    public static byte[] BuildDefeat(int sequence, byte hostileRole, byte maximumRole = LastHostileRole)
    {
        if (maximumRole >= 128 || hostileRole < FirstHostileRole || hostileRole > maximumRole)
            throw new ArgumentOutOfRangeException(nameof(hostileRole));
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventDefeat, 7);
        bits.Write(hostileRole, 7);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 4);
    }

    public static byte[] BuildKnockoutCount(int sequence, ushort count, ushort maximum = HostileCount)
    {
        if (count > maximum)
            throw new ArgumentOutOfRangeException(nameof(count));
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventKnockoutCount, 7);
        bits.Write(PlayerObjectId, 10);
        bits.Write(count, 14);
        bits.Write(0, 8);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 8);
    }

    public static byte[] BuildQuestEvaluation(int sequence, bool completed)
    {
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventQuestCommand, 7);
        bits.Write(33, 16);
        bits.Write(completed ? 1u : 0u, 16);
        for (var index = 0; index < 7; index++)
            bits.Write(0, 16);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 20);
    }

    public static byte[] BuildOutcome(byte selector)
    {
        if (selector is not 1 and not 2)
            throw new ArgumentOutOfRangeException(nameof(selector));
        return [(byte)((ushort)BattleOpcode.TutorialOutcome >> 8),
            (byte)((ushort)BattleOpcode.TutorialOutcome & 0xFF), selector];
    }

    public static byte[] BuildSettlement(BattleOpcode opcode)
    {
        if (opcode is not BattleOpcode.BattleResultPrimary and
            not BattleOpcode.BattleResultSecondary)
        {
            throw new ArgumentOutOfRangeException(nameof(opcode));
        }
        return [(byte)((ushort)opcode >> 8), (byte)((ushort)opcode & 0xFF), 0, 0, 0, 0];
    }

    public static bool IsHostile(byte role)
        => role is >= FirstHostileRole and <= LastHostileRole;

    public static bool IsFriendly(byte role)
        => role == PlayerRole;

    private static byte[] BuildNpcSpawn(
        int sequence,
        TutorialNpcSpawn spawn,
        byte role)
        => TutorialNpcGroupCodec.Build(sequence, spawn, [], role, InitialHealth, InitialHealth);

    public static byte[] BuildSimulationActivation(int sequence)
    {
        var bits = new LeastSignificantBitWriter();
        bits.Write(EventSimulationActivation, 7);
        bits.Write(0, 7);
        return BuildWorldEvent(sequence, bits, 4);
    }

    private static byte[] BuildWorldEvent(
        int sequence,
        LeastSignificantBitWriter bits,
        int payloadLength)
    {
        var payload = bits.ToArray();
        if (payload.Length > payloadLength)
            throw new InvalidOperationException("Battle event exceeded its wire allocation.");
        var packet = new byte[7 + payloadLength];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(5), 0);
        payload.CopyTo(packet, 7);
        return packet;
    }

    private static byte[] BuildBodyless(BattleOpcode opcode)
        => [(byte)((ushort)opcode >> 8), (byte)opcode];

    private sealed class LeastSignificantBitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bitLength;

        public void Write(uint value, int bitCount)
        {
            if (bitCount is <= 0 or > 32 ||
                (bitCount < 32 && value >= (1u << bitCount)))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            for (var index = 0; index < bitCount; index++)
            {
                var byteIndex = _bitLength >> 3;
                if (byteIndex == _bytes.Count)
                    _bytes.Add(0);
                if (((value >> index) & 1) != 0)
                    _bytes[byteIndex] |= checked((byte)(1 << (_bitLength & 7)));
                _bitLength++;
            }
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
