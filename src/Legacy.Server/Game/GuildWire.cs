using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the guild.</summary>
public static class GuildWire
{
    public const ushort Result = 0x0A04, Formed = 0x0C01, Left = 0x0C02, Disbanded = 0x0C04, RosterAnswer = 0x0C05,
        Offer = 0x7101, Joined = 0x7102, Declined = 0x7103, Withdrawn = 0x7104, Block = 0x7105, Welcome = 0x7106,
        MemberLeft = 0x710B, GuildEnded = 0x710C, InviteEnded = 0x710D, Decided = 0x7110, LoggedIn = 0x6A53, LoggedOut = 0x6A54;

    /// <summary>The bytes of a member row before its state: id, flags, rank and 45 bytes the client's roster draws nothing from.</summary>
    private const int UndrawnBytes = 45;

    /// <summary>The kind of 7110 that belongs to the Disband task.</summary>
    private const byte DisbandKind = 1;

    /// <summary>One row of 0C05.</summary>
    public sealed record Row(int Id, byte Rank, byte State, byte[] Name, ushort Origin, byte Status, byte Title);

    public static byte[] BuildResult(int sequence, int code) => Build(Result, writer =>
    {
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
    });

    /// <summary>0C01 [seq][0] and the block of the new guild's Master.</summary>
    public static byte[] BuildFormed(int sequence, int guildId, string name) => Build(Formed, writer =>
    {
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        WriteBlock(writer, guildId, GuildRules.Master, name);
    });

    /// <summary>0C02 [seq][0].</summary>
    public static byte[] BuildLeft(int sequence) => Build(Left, writer =>
    {
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
    });

    /// <summary>0C04 [seq][0].</summary>
    public static byte[] BuildDisbanded(int sequence) => Build(Disbanded, writer =>
    {
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
    });

    /// <summary>7110 of kind 1.</summary>
    public static byte[] BuildDisbandDecided() => Build(Decided, static writer =>
    {
        writer.WriteInt32(0);
        writer.WriteByte(DisbandKind);
    });

    /// <summary>7105, the block of a member, or the empty one (id 0, 7 bytes) of a character without a guild.</summary>
    public static byte[] BuildBlock(int guildId, byte rank, string name) => Build(Block, writer => WriteBlock(writer, guildId, rank, name));

    /// <summary>7106, the block of a member who just joined.</summary>
    public static byte[] BuildWelcome(int guildId, byte rank, string name) => Build(Welcome, writer =>
        WriteBlock(writer, Positive(guildId), rank, name));

    public static byte[] BuildOffer(int inviterId, byte[] inviter, ushort origin, string guild) => Build(Offer, writer =>
    {
        writer.WriteInt32(inviterId);
        writer.WriteUInt16(Origin(origin));
        WriteName(writer, inviter);
        WriteGuild(writer, guild);
    });

    public static byte[] BuildJoined(int member, string guild, byte[] name, int inviter) => Build(Joined, writer =>
    {
        writer.WriteInt32(member);
        WriteGuild(writer, guild);
        WriteName(writer, name);
        writer.WriteInt32(inviter);
    });

    public static byte[] BuildDeclined(int targetBody) => Build(Declined, writer => writer.WriteInt32(targetBody));

    public static byte[] BuildWithdrawn(int inviterId, int reason) => Build(Withdrawn, writer =>
    {
        writer.WriteInt32(inviterId);
        writer.WriteInt32(reason);
    });

    public static byte[] BuildMemberLeft(byte[] name, ushort origin) => Build(MemberLeft, writer =>
    {
        WriteName(writer, name);
        writer.WriteUInt16(Origin(origin));
    });

    public static byte[] BuildGuildEnded() => Build(GuildEnded, static _ => { });

    public static byte[] BuildInviteEnded() => Build(InviteEnded, static writer => writer.WriteInt32(0));

    public static byte[] BuildPresence(bool online, int id, byte[] name, ushort origin) => Build(online ? LoggedIn : LoggedOut, writer =>
    {
        writer.WriteInt32(id);
        WriteName(writer, name);
        writer.WriteUInt16(Origin(origin));
    });

    /// <summary>
    /// 0C05: the capacity and at most <see cref="GuildRules.HardCapacity"/> rows, each with its name (its flag 1: a row without one makes
    /// the client ask 0C14).
    /// </summary>
    public static byte[] BuildRoster(int sequence, byte capacity, IReadOnlyList<Row> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > GuildRules.HardCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), $"the client's roster holds {GuildRules.HardCapacity} rows");
        return Build(RosterAnswer, writer =>
        {
            writer.WriteInt32(sequence);
            writer.WriteInt32(0);
            writer.WriteUInt16(Math.Clamp(capacity, (byte)1, (byte)GuildRules.HardCapacity));
            writer.WriteUInt16((ushort)rows.Count);
            foreach (var row in rows)
            {
                writer.WriteInt32(Positive(row.Id));
                writer.WriteByte(0);
                writer.WriteByte(row.Rank);
                writer.WriteBytes(new byte[UndrawnBytes]);
                writer.WriteByte(row.State);
                writer.WriteByte(1);
                WriteName(writer, row.Name);
                writer.WriteUInt16(Origin(row.Origin));
                writer.WriteByte(row.Status);
                writer.WriteByte(row.Title);
            }
        });
    }

    /// <summary>
    /// A member's name and origin as the client's lines carry them (<see cref="TownChat.LineOf"/>: an origin outside its range is 0).
    /// </summary>
    public static (byte[] Name, ushort Origin) LineOf(GuildMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return (PartyWire.Bare(Encoding.UTF8.GetBytes(member.Name)), Origin(unchecked((ushort)member.Origin)));
    }

    private static void WriteBlock(NetworkPacketWriter writer, int guildId, byte rank, string name)
    {
        writer.WriteInt32(guildId);
        writer.WriteByte(0);
        writer.WriteByte(guildId == 0 ? (byte)0 : rank);
        if (guildId == 0)
            writer.WriteByte(0);
        else
            WriteGuild(writer, name);
    }

    private static void WriteGuild(NetworkPacketWriter writer, string name)
    {
        writer.WriteBytes(Encoding.ASCII.GetBytes(GuildRules.WireName(name)));
        writer.WriteByte(0);
    }

    private static void WriteName(NetworkPacketWriter writer, byte[] name)
    {
        writer.WriteBytes(PartyWire.Bare(name));
        writer.WriteByte(0);
    }

    private static ushort Origin(ushort origin) => origin is >= TownChat.FirstOrigin and <= TownChat.LastOrigin ? origin : (ushort)0;

    private static int Positive(int id) => id > 0 ? id : throw new ArgumentOutOfRangeException(nameof(id), "an id of the guild is above 0");

    private static byte[] Build(ushort opcode, Action<NetworkPacketWriter> write)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        write(writer);
        return writer.ToArray();
    }
}
