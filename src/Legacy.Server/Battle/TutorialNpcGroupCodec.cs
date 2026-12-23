using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>Legacy event29 can materialize up to nine roles for one authored NPC object.</summary>
public static class TutorialNpcGroupCodec
{
    public const int MaximumGroupSize = 9;
    public const byte UnusedRole = 128;

    public static byte[] Build(int sequence, TutorialNpcSpawn spawn,
        ReadOnlySpan<byte> subordinateRoles, byte leaderRole,
        ushort leaderHealth, ushort combinedHealth)
    {
        ArgumentNullException.ThrowIfNull(spawn);
        if (spawn.ObjectId >= 768 || spawn.Heading > 7)
            throw new ArgumentOutOfRangeException(nameof(spawn));
        if (subordinateRoles.Length >= MaximumGroupSize || leaderRole is 0 or >= UnusedRole)
            throw new ArgumentOutOfRangeException(nameof(leaderRole));
        if (leaderHealth is 0 or > 1600 || combinedHealth > 5600 ||
            combinedHealth < leaderHealth ||
            (subordinateRoles.IsEmpty && combinedHealth != leaderHealth) ||
            (!subordinateRoles.IsEmpty && combinedHealth - leaderHealth < subordinateRoles.Length))
            throw new ArgumentOutOfRangeException(nameof(combinedHealth));
        Span<bool> seen = stackalloc bool[128];
        seen.Clear();
        seen[leaderRole] = true;
        foreach (var role in subordinateRoles)
        {
            if (role is 0 or >= UnusedRole || seen[role])
                throw new ArgumentOutOfRangeException(nameof(subordinateRoles));
            seen[role] = true;
        }

        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 29, 7);
        Write(payload, ref cursor, spawn.ObjectId, 10);
        Write(payload, ref cursor, (uint)(spawn.AuthoredX / 10), 7);
        Write(payload, ref cursor, (uint)(spawn.AuthoredZ / 10), 7);
        Write(payload, ref cursor, combinedHealth, 13);
        Write(payload, ref cursor, leaderHealth, 11);
        Write(payload, ref cursor, 0, 3); // Three independent zero flags.
        Write(payload, ref cursor, spawn.Heading, 3);
        foreach (var role in subordinateRoles) Write(payload, ref cursor, role, 8);
        Write(payload, ref cursor, leaderRole, 8);
        for (var index = subordinateRoles.Length + 1; index < MaximumGroupSize; index++)
            Write(payload, ref cursor, UnusedRole, 8);
        return packet; // Zero terminator and padding.
    }

    private static void Write(Span<byte> bytes, ref int cursor, uint value, int count)
    {
        for (var bit = 0; bit < count; bit++, cursor++)
            if (((value >> bit) & 1) != 0) bytes[cursor >> 3] |= (byte)(1 << (cursor & 7));
    }
}
