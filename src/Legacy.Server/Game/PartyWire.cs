using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the party (<see cref="Party"/>), each in the shape of its parser and within the client's bounds.</summary>
internal static class PartyWire
{
    public const ushort Result = 0x0A04;
    public const ushort Offer = 0x6B01, Joined = 0x6B02, Roster = 0x6B03, Declined = 0x6B04, Withdrawn = 0x6B05,
        Left = 0x6B06, Expelled = 0x6B07, Leader = 0x6B08, Disbanded = 0x6B09, LinkLost = 0x6B0A, Back = 0x6B0B;

    /// <summary>The id the client knows its own entry by (<see cref="GameWireCodec.PlayerEntityId"/>).</summary>
    public const int Self = GameWireCodec.PlayerEntityId;

    /// <summary>The members a party holds (the client's four slots).</summary>
    public const int Capacity = 4;

    /// <summary>One member as 6B02, 6B03 and the room state carry it: its id, name, origin, and whether it has a connection (c).</summary>
    public sealed record Entry(int Id, byte[] Name, ushort Origin, bool Linked);

    /// <summary>0A04 [seq][code], 8 bytes.</summary>
    public static byte[] BuildResult(int sequence, int code)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Result);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        return writer.ToArray();
    }

    /// <summary>
    /// 6B01 to the target: the inviter's body, its origin and name, and its Invite Message; an empty one gives the question 0x700AD,
    /// another 0x700AC with the message in front.
    /// </summary>
    public static byte[] BuildOffer(int inviterBody, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> message = default)
    {
        if (message.Length > Domain.CommunicationValues.MessageBytes || message.IndexOf((byte)0) >= 0)
            throw new ArgumentOutOfRangeException(nameof(message), "a message is 60 bytes at most, without a NUL");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Offer);
        writer.WriteInt32(Body(inviterBody));
        writer.WriteUInt16(Origin(origin));
        writer.WriteBytes(Name(name));
        writer.WriteByte(0);
        writer.WriteBytes(message);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>6B02 to a member: the new member's entry (the client sets its c to 1 itself).</summary>
    public static byte[] BuildJoined(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Joined);
        writer.WriteInt32(Member(entry.Id));
        writer.WriteUInt16(Origin(entry.Origin));
        writer.WriteUInt16(0);
        writer.WriteBytes(Name(entry.Name));
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>
    /// 6B03 to the new member: the others in the order they joined, and the leader's index (N when it is the new member itself).
    /// </summary>
    public static byte[] BuildRoster(IReadOnlyList<Entry> others, int leaderIndex)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (others.Count is < 1 or >= Capacity)
            throw new ArgumentOutOfRangeException(nameof(others), "a roster names one to three other members");
        if (leaderIndex < 0 || leaderIndex > others.Count)
            throw new ArgumentOutOfRangeException(nameof(leaderIndex), "the leader is one of the others or the new member");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Roster);
        writer.WriteByte((byte)others.Count);
        writer.WriteByte((byte)leaderIndex);
        foreach (var entry in others)
        {
            writer.WriteInt32(Member(entry.Id));
            writer.WriteUInt16(Origin(entry.Origin));
            writer.WriteUInt16(0);
            writer.WriteBytes(Name(entry.Name));
            writer.WriteByte(0);
            writer.WriteByte(entry.Linked ? (byte)1 : (byte)0);
        }
        return writer.ToArray();
    }

    /// <summary>6B04 to the inviter: the target's body as its 0601 named it.</summary>
    public static byte[] BuildDeclined(int targetBody)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Declined);
        writer.WriteInt32(Body(targetBody));
        return writer.ToArray();
    }

    /// <summary>6B05 to the target: the inviter's body (the id of its 6B01) and the reason.</summary>
    public static byte[] BuildWithdrawn(int inviterBody, int reason)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Withdrawn);
        writer.WriteInt32(Body(inviterBody));
        writer.WriteInt32(reason);
        return writer.ToArray();
    }

    /// <summary>6B06..6B0B: one member's id, <see cref="Self"/> to the subject's own connection.</summary>
    public static byte[] BuildMember(ushort opcode, int id)
    {
        if (opcode is not (Left or Expelled or Leader or Disbanded or LinkLost or Back))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        // 6B0A / 6B0B go only to the others; 6B06..6B09 name the subject by 0x100 on its own connection.
        if (id < SocialId.Base && (id != Self || opcode is LinkLost or Back))
            throw new ArgumentOutOfRangeException(nameof(id), "a member is named by its social id, or by 0x100 to itself");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(id);
        return writer.ToArray();
    }

    /// <summary>The name up to its first NUL and at most 30 bytes, never inside a character.</summary>
    public static byte[] Bare(byte[] name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var end = Array.IndexOf(name, (byte)0);
        var length = Math.Min(end >= 0 ? end : name.Length, TownChat.NameBytes);
        // A UTF-8 continuation byte (10xxxxxx) at the cut means the cut is inside a character: step back to its start.
        while (length > 0 && length < name.Length && (name[length] & 0xC0) == 0x80)
            length--;
        return name[..length];
    }

    private static int Body(int body) => body is >= ScenePresence.FirstEntityId and <= ScenePresence.LastEntityId
        ? body
        : throw new ArgumentOutOfRangeException(nameof(body), "an invitation names a body of the scene");

    private static int Member(int id) => id >= SocialId.Base
        ? id
        : throw new ArgumentOutOfRangeException(nameof(id), "a member is named by its social id");

    private static ushort Origin(ushort origin) => origin <= TownChat.LastOrigin
        ? origin
        : throw new ArgumentOutOfRangeException(nameof(origin), "an origin is 0 or one the creation screen offers");

    private static ReadOnlySpan<byte> Name(ReadOnlySpan<byte> name) =>
        name.Length <= TownChat.NameBytes && name.IndexOf((byte)0) < 0
            ? name
            : throw new ArgumentOutOfRangeException(nameof(name), "a name is 30 bytes at most, without a NUL");
}
