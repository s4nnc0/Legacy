using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>The player's Musou in the First Battle (task 573) under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
internal static class TutorialRetailMusou
{
    /// <summary>The client's Musou request and Musou finish (6-bit C2S events).</summary>
    internal const byte RequestEvent = 28, FinishEvent = 43;

    /// <summary>The approval and the end of the hold: 7-bit events without a body.</summary>
    internal const byte ApprovalEvent = 64, ReleaseEvent = 90;

    /// <summary>Event 64: <c>65 | sequence (i32 BE) | 00 00</c>, then 64 (7 bits) and the 7-bit terminator: 9 bytes.</summary>
    internal static byte[] BuildApproval(int sequence) => Build(sequence, ApprovalEvent);

    /// <summary>Event 90: <c>65 | sequence (i32 BE) | 00 00</c>, then 90 (7 bits) and the 7-bit terminator: 9 bytes.</summary>
    internal static byte[] BuildRelease(int sequence) => Build(sequence, ReleaseEvent);

    private static byte[] Build(int sequence, byte id)
    {
        var packet = new byte[9];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        packet[7] = id;
        // The 7-bit terminator and the padding stay 0.
        return packet;
    }

    /// <summary>The C2S 43 events of a world report that <see cref="ClientWorldEventCodec.TryReadOrderedEvents"/> has read.</summary>
    internal static int CountFinishes(ReadOnlySpan<byte> payload)
    {
        var lengths = ClientWorldEventCodec.SupportedEventBodyBitLengths;
        var total = payload.Length * 8;
        var cursor = 0;
        var finishes = 0;
        while (total - cursor >= 6)
        {
            var id = 0;
            for (var bit = 0; bit < 6; bit++, cursor++)
                id |= ((payload[cursor >> 3] >> (cursor & 7)) & 1) << bit;
            if (id == 0 || id >= lengths.Length)
                break;
            if (id == FinishEvent)
                finishes++;
            cursor += lengths[id];
        }
        return finishes;
    }
}
