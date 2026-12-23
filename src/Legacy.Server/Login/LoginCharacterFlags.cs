using System.Buffers.Binary;

namespace Legacy.Server.Login;

/// <summary>The eight u32 fields that close each character descriptor of the account login reply.</summary>
public static class LoginCharacterFlags
{
    public const uint MainCommands = 0x40000000;
    public const int DescriptorTailLength = 32;

    public static byte[] DescriptorTail()
    {
        var tail = new byte[DescriptorTailLength];
        BinaryPrimitives.WriteUInt32BigEndian(tail.AsSpan(28), MainCommands);
        return tail;
    }
}
