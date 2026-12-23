using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// The packets of the Friends class (<see cref="Friends"/>), each in the shape of its parser and within the client's bounds.
/// </summary>
internal static class FriendsWire
{
    public const ushort Result = 0x0A04, Added = 0x0401, Done = 0x0402, Sharing = 0x040A, List = 0x040C, View = 0x040D;
    public const ushort Requested = 0x6901, Accepted = 0x6902, Refused = 0x6903, Withdrawn = 0x6904;

    /// <summary>The A field of 040C; the value of the empty list of before.</summary>
    public const ushort ListA = 12;

    /// <summary>The rows the 040C parser and its handler hold (200 places, a 0x2580-byte buffer of 200 rows).</summary>
    public const int ClientRows = 200;

    /// <summary>The characters a name of a 040C row may have.</summary>
    public const int ListNameCharacters = 10;

    /// <summary>0A04 [seq][code], 8 bytes.</summary>
    public static byte[] BuildResult(int sequence, int code)
    {
        var writer = Begin(Result, sequence);
        writer.WriteInt32(code);
        return writer.ToArray();
    }

    /// <summary>0A04 [seq][code][u32 count], 12 bytes.</summary>
    public static byte[] BuildResult(int sequence, int code, int count)
    {
        var writer = Begin(Result, sequence);
        writer.WriteInt32(code);
        writer.WriteInt32(count);
        return writer.ToArray();
    }

    /// <summary>0401 [seq][0][u32 body].</summary>
    public static byte[] BuildAdded(int sequence, int body)
    {
        var writer = Begin(Added, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(body);
        return writer.ToArray();
    }

    /// <summary>[seq][result] on 0402, 040A or 040D.</summary>
    public static byte[] BuildAnswer(ushort opcode, int sequence, int result)
    {
        if (opcode is not (Done or Sharing or View))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    /// <summary>The fourth byte after a row's origin.</summary>
    public const byte Absent = 0, Town = 1, Preparing = 2, InAction = 3, InBattle = 4;

    /// <summary>One row of the friend list as 040C carries it.</summary>
    public readonly record struct Row(int Id, byte[] Name, ushort Origin)
    {
        /// <summary>The friend's state; the 0411 rows carry none.</summary>
        public byte Status { get; init; }

        /// <summary>Whether the own list is open to this friend.</summary>
        public bool Open { get; init; }
    }

    /// <summary>The row of a friend: its id, its bare name cut at ten characters and 30 bytes, its origin or 0, and its state.</summary>
    public static Row RowOf(int characterId, string name, short origin, byte status = Absent)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new Row(SocialId.Of(characterId), ListName(name),
            (int)origin is >= TownChat.FirstOrigin and <= TownChat.LastOrigin ? (ushort)origin : (ushort)0) { Status = status };
    }

    /// <summary>
    /// The name up to its first NUL, cut at ten characters (never inside a surrogate pair) and at 30 bytes (never inside a character).
    /// </summary>
    public static byte[] ListName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var end = name.IndexOf('\0');
        if (end >= 0)
            name = name[..end];
        var characters = 0;
        var at = 0;
        var bytes = 0;
        while (at < name.Length && characters < ListNameCharacters)
        {
            var width = char.IsHighSurrogate(name[at]) && at + 1 < name.Length && char.IsLowSurrogate(name[at + 1]) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(name.AsSpan(at, width));
            if (bytes + size > TownChat.NameBytes || characters + width > ListNameCharacters)
                break;
            bytes += size;
            characters += width;
            at += width;
        }
        return Encoding.UTF8.GetBytes(name[..at]);
    }

    /// <summary>040C [seq][0][A][N] N rows [T = N].</summary>
    public static byte[] BuildList(int sequence, IReadOnlyList<Row> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > FriendStoreLimit)
            throw new ArgumentOutOfRangeException(nameof(rows), "a friend list carries at most the limit of rows");
        var writer = Begin(List, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(ListA);
        writer.WriteUInt16((ushort)rows.Count);
        foreach (var row in rows)
        {
            if (row.Id < SocialId.Base || row.Name.Length > TownChat.NameBytes || row.Name.AsSpan().IndexOf((byte)0) >= 0 ||
                row.Origin > TownChat.LastOrigin || row.Status > InBattle)
                throw new ArgumentOutOfRangeException(nameof(rows), "a row names a character id, a name of 30 bytes at most, an origin of 59 at most and a state of 4 at most");
            writer.WriteInt32(row.Id);
            writer.WriteBytes(row.Name);
            writer.WriteByte(0);
            writer.WriteUInt16(row.Origin);
            writer.WriteByte(row.Open ? (byte)1 : (byte)0);
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(row.Status);
        }
        writer.WriteUInt16((ushort)rows.Count);
        return writer.ToArray();
    }

    private const int FriendStoreLimit = Persistence.FriendStore.Limit;

    /// <summary>
    /// 040D [seq][0][u32 N] N rows [u32 id][name][00][u16 origin]: a friend's list, at most the limit of rows (the parser holds 200 and
    /// does not check N).
    /// </summary>
    public static byte[] BuildView(int sequence, IReadOnlyList<Row> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > FriendStoreLimit)
            throw new ArgumentOutOfRangeException(nameof(rows), "a friend's list carries at most the limit of rows");
        var writer = Begin(View, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(rows.Count);
        foreach (var row in rows)
        {
            if (row.Id < SocialId.Base || row.Name.Length > TownChat.NameBytes || row.Name.AsSpan().IndexOf((byte)0) >= 0 || row.Origin > TownChat.LastOrigin)
                throw new ArgumentOutOfRangeException(nameof(rows), "a row names a character id, a name of 30 bytes at most and an origin of 59 at most");
            writer.WriteInt32(row.Id);
            writer.WriteBytes(row.Name);
            writer.WriteByte(0);
            writer.WriteUInt16(row.Origin);
        }
        return writer.ToArray();
    }

    /// <summary>The longest message of a request.</summary>
    public const int MessageBytes = Domain.CommunicationValues.MessageBytes;

    /// <summary>
    /// 6901 to the target: the asker's body, its origin and name, and its Friend Message; an empty one gives the question 0x700B7, another
    /// 0x700B6 with the message in front.
    /// </summary>
    public static byte[] BuildRequested(int askerBody, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> message = default)
    {
        if (message.Length > MessageBytes || message.IndexOf((byte)0) >= 0)
            throw new ArgumentOutOfRangeException(nameof(message), "a message is 60 bytes at most, without a NUL");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Requested);
        writer.WriteInt32(Body(askerBody));
        WriteNamed(writer, name, origin);
        writer.WriteBytes(message);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>
    /// 6902 (accepted) or 6903 (refused, withdrawn, gone) to the asker: the body its 0404 named, that character's origin and name.
    /// </summary>
    public static byte[] BuildAnswered(ushort opcode, int targetBody, ReadOnlySpan<byte> name, ushort origin)
    {
        if (opcode is not (Accepted or Refused))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(Body(targetBody));
        WriteNamed(writer, name, origin);
        return writer.ToArray();
    }

    /// <summary>6904 to the target: the asker's body and the code.</summary>
    public static byte[] BuildWithdrawn(int askerBody, int code)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Withdrawn);
        writer.WriteInt32(Body(askerBody));
        writer.WriteInt32(code);
        return writer.ToArray();
    }

    private static int Body(int body) => body is >= ScenePresence.FirstEntityId and <= ScenePresence.LastEntityId
        ? body
        : throw new ArgumentOutOfRangeException(nameof(body), "a request names a body of the scene");

    private static void WriteNamed(NetworkPacketWriter writer, ReadOnlySpan<byte> name, ushort origin)
    {
        if (name.Length > TownChat.NameBytes || name.IndexOf((byte)0) >= 0)
            throw new ArgumentOutOfRangeException(nameof(name), "a name is 30 bytes at most, without a NUL");
        if (origin > TownChat.LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "an origin is 0 or one the creation screen offers");
        writer.WriteUInt16(origin);
        writer.WriteUInt16((ushort)name.Length);
        writer.WriteBytes(name);
    }

    public static (byte[] Name, ushort Origin) Named(Character character) => TownChat.LineOf(character);

    private static NetworkPacketWriter Begin(ushort opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        return writer;
    }
}
