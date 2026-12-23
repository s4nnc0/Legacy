using System.Buffers.Binary;

namespace Legacy.Server.Battle;

internal static class TutorialRetailFall
{
    /// <summary>The fall to the recovery.</summary>
    internal static readonly TimeSpan ReviveWait = TimeSpan.FromSeconds(1.5);

    internal static readonly TimeSpan RetailReviveEarliest = TimeSpan.FromSeconds(0.95), RetailReviveLatest = TimeSpan.FromSeconds(1.8);

    /// <summary>Where the player comes back: the attempt's start.</summary>
    internal const byte ReviveX = 12, ReviveZ = 16;

    /// <summary>The heading of the start.</summary>
    internal const byte ReviveHeading = 4;

    internal const byte ReviveMode = 0;

    /// <summary>The Instructor's lines after the first recovery: #52 and #53.</summary>
    internal const ushort RecoverLine = 52, UpgradesLine = 53;

    /// <summary>Event 28's places: 0..0x4F, the reader's bound.</summary>
    private const int PlaceLimit = 0x4F;

    /// <summary>
    /// Event 7 for role 0: <c>65 | sequence (i32 BE) | 00 00</c>, then LSB first 7 (7 bits), the role 0 (7) and the terminator.
    /// </summary>
    internal static byte[] BuildPlayerFall(int sequence) => Build(sequence, 4, [(7, 7), (TutorialStageCodec.PlayerRole, 7)]);

    /// <summary>
    /// Event 28: <c>65 | sequence (i32 BE) | 00 00</c>, then LSB first 28 (7 bits), x (7), z (7), the heading (3), the mode (3) and the
    /// terminator: 34 bits in 5 bytes.
    /// </summary>
    internal static byte[] BuildRevive(int sequence, byte x, byte z, byte heading, byte mode)
    {
        if (x > PlaceLimit || z > PlaceLimit)
            throw new ArgumentOutOfRangeException(nameof(x), "Event 28 places at 0..0x4F.");
        if (heading > 7 || mode > 7)
            throw new ArgumentOutOfRangeException(nameof(heading), "Event 28's heading and mode are 3 bits.");
        return Build(sequence, 5, [(28, 7), (x, 7), (z, 7), (heading, 3), (mode, 3)]);
    }

    private static byte[] Build(int sequence, int payloadLength, ReadOnlySpan<(uint Value, int Bits)> fields)
    {
        var packet = new byte[7 + payloadLength];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        foreach (var (value, bits) in fields)
            for (var bit = 0; bit < bits; bit++, cursor++)
                if (((value >> bit) & 1) != 0)
                    packet[7 + (cursor >> 3)] |= (byte)(1 << (cursor & 7));
        // The 7-bit terminator and the padding stay 0.
        return packet;
    }
}
