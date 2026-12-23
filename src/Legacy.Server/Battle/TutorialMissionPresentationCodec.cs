using System.Buffers.Binary;

namespace Legacy.Server.Battle;

public static class TutorialMissionPresentationCodec
{
    internal const uint ResourceGroupStride = 65534;
    internal const ushort ResourceGroup = 1179;
    internal const uint TaskTextResourceBase = 0x049AF6CA;
    internal const ushort LocalTextCount = 113;

    public static byte[] BuildNotification(int sequence, ushort localText)
        => BuildText(sequence, 0, localText);

    public static byte[] BuildObjective(int sequence, ushort localText)
        => BuildText(sequence, 65, localText);

    public static byte[] BuildClearObjective(int sequence) => Build(sequence, 66, []);

    public static byte[] BuildSpeech(int sequence, ushort localText, ushort authoredActor)
    {
        ValidateText(localText);
        if (authoredActor >= 768)
            throw new ArgumentOutOfRangeException(nameof(authoredActor));
        // These are authored team/index values, NOT damage/network role IDs.
        return Build(sequence, 2, [localText, (ushort)(authoredActor >> 8),
            (ushort)(authoredActor & 255)]);
    }

    public static byte[] BuildReferencedSpeech(int sequence, ushort localText,
        ushort authoredActor, ushort referencedActor)
    {
        ValidateText(localText);
        if (authoredActor >= 768)
            throw new ArgumentOutOfRangeException(nameof(authoredActor));
        if (referencedActor >= 768)
            throw new ArgumentOutOfRangeException(nameof(referencedActor));
        return Build(sequence, 74, [localText, (ushort)(referencedActor >> 8),
            (ushort)(referencedActor & 255), (ushort)(authoredActor >> 8),
            (ushort)(authoredActor & 255)]);
    }

    private static byte[] BuildText(int sequence, ushort command, ushort localText)
    {
        ValidateText(localText);
        return Build(sequence, command, [localText]);
    }

    private static void ValidateText(ushort localText)
    {
        if (localText >= LocalTextCount)
            throw new ArgumentOutOfRangeException(nameof(localText));
    }

    private static byte[] Build(int sequence, ushort command, ReadOnlySpan<ushort> arguments)
    {
        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        WriteBits(packet.AsSpan(7), ref cursor, 22, 7);
        WriteBits(packet.AsSpan(7), ref cursor, command, 16);
        for (var index = 0; index < 8; index++)
            WriteBits(packet.AsSpan(7), ref cursor,
                index < arguments.Length ? arguments[index] : 0u, 16);
        // Seven-bit terminator and final padding are zero-initialized.
        return packet;
    }

    private static void WriteBits(Span<byte> bytes, ref int cursor, uint value, int count)
    {
        for (var bit = 0; bit < count; bit++, cursor++)
            if (((value >> bit) & 1) != 0)
                bytes[cursor >> 3] |= (byte)(1 << (cursor & 7));
    }
}
