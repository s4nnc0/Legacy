using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class MailWireCodec
{
    public const int ListCapacity = 100;

    public const int RecipientCapacity = 200;

    /// <summary>Longest inbox row the reader accepts.</summary>
    public const int InboxRowLimit = 0x88;

    /// <summary>Longest outbox row the reader accepts.</summary>
    public const int OutboxRowLimit = 0xE0;

    /// <summary>Names per outbox record.</summary>
    public const int OutboxRecipients = 4;

    /// <summary>The largest body blob the reader accepts.</summary>
    public const int BodyLength = 0xE18;

    public const int NameLength = 31;
    public const int SubjectLength = 0x49;
    /// <summary>Bit 1 of a row's flags.</summary>
    private const ushort LockedFlag = 2;

    /// <summary>One message as both listings and the reader need it.</summary>
    public sealed record MailMessage(
        int Id,
        string Sender,
        IReadOnlyList<string> Recipients,
        string Subject,
        string Body)
    {
        public bool Unread { get; init; }

        /// <summary>Seconds since 1970: the client draws this as the Date column.</summary>
        public int Sent { get; init; }

        /// <summary>Locked messages cannot be discarded until they are unlocked.</summary>
        public bool Locked { get; init; }

        /// <summary>The sender's character id.</summary>
        public int SenderId { get; init; }
    }

    /// <summary>One name the player may write to.</summary>
    public readonly record struct MailRecipient(
        int Id,
        string Name,
        ushort Value,
        byte First,
        byte Second,
        byte Third);

    /// <summary><c>16:1</c>.</summary>
    public static byte[] BuildInbox(int requestId, IReadOnlyList<MailMessage> messages)
    {
        var writer = Begin(GameOpcode.MailInbox, requestId, messages.Count, ListCapacity);
        foreach (var message in messages)
        {
            var entry = new NetworkPacketWriter();
            entry.WriteInt32(message.Id);
            entry.WriteInt32(message.Sent);
            entry.WriteInt32(message.SenderId);
            WriteText(entry, Login.CharacterNames.Wire(message.Sender), NameLength);
            entry.WriteUInt16(0);
            entry.WriteUInt16(message.Locked ? LockedFlag : (ushort)0);
            WriteText(entry, message.Subject, SubjectLength);
            var bytes = entry.ToArray();
            writer.WriteUInt16((ushort)bytes.Length);
            writer.WriteBytes(bytes);
            writer.WriteByte(message.Unread ? (byte)1 : (byte)0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildOutbox(int requestId, IReadOnlyList<MailMessage> messages)
    {
        var writer = Begin(GameOpcode.MailOutbox, requestId, messages.Count, ListCapacity);
        foreach (var message in messages)
        {
            var entry = new NetworkPacketWriter();
            entry.WriteInt32(message.Id);
            entry.WriteInt32(message.Sent);
            for (var index = 0; index < OutboxRecipients; index++)
            {
                WriteText(
                    entry,
                    index < message.Recipients.Count ? Login.CharacterNames.Wire(message.Recipients[index]) : string.Empty,
                    NameLength);
                entry.WriteUInt16(0);
            }
            WriteText(entry, message.Subject, SubjectLength);
            var bytes = entry.ToArray();
            writer.WriteUInt16((ushort)bytes.Length);
            writer.WriteBytes(bytes);
        }
        return writer.ToArray();
    }

    /// <summary>The longest body text the reader accepts.</summary>
    public const int BodyTextLength = 0xE11;

    /// <summary><c>16:3</c>, the body of one message.</summary>
    public static byte[] BuildBody(int requestId, int context, string text)
    {
        var body = Clamp(text, BodyTextLength);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.MailBody);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteInt32(context);
        writer.WriteUInt16((ushort)(4 + body.Length));
        writer.WriteUInt16(0);
        writer.WriteUInt16((ushort)body.Length);
        writer.WriteBytes(body);
        return writer.ToArray();
    }

    /// <summary><c>16:4</c>, the body of a message already sent - what the Outbox opens.</summary>
    public static byte[] BuildSentBody(int requestId, string text)
    {
        var body = Clamp(text, BodyTextLength);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.MailSentBody);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16((ushort)(2 + body.Length));
        writer.WriteUInt16((ushort)body.Length);
        writer.WriteBytes(body);
        return writer.ToArray();
    }

    public const int DiscardAccepted = 0;

    /// <summary><c>16:5</c>, the answer to Discard.</summary>
    public static byte[] BuildDiscardResult(int requestId, int result = DiscardAccepted)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.MailDiscard);
        writer.WriteInt32(requestId);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    public static byte[] BuildRecipients(
        int requestId,
        IReadOnlyList<MailRecipient> recipients,
        ushort? trailer = null)
    {
        var writer = Begin(
            GameOpcode.MailCompose, requestId, recipients.Count, RecipientCapacity);
        foreach (var recipient in recipients)
        {
            writer.WriteInt32(recipient.Id);
            if (recipient.Id == 0)
                continue;
            writer.WriteBytes(Clamp(Login.CharacterNames.Wire(recipient.Name), 30));
            writer.WriteByte(0);
            writer.WriteUInt16(recipient.Value);
            writer.WriteByte(recipient.First);
            writer.WriteByte(recipient.Second);
            writer.WriteByte(recipient.Third);
        }
        writer.WriteUInt16(trailer ?? (ushort)recipients.Count);
        return writer.ToArray();
    }

    /// <summary>The result envelope that makes compose inspect per-recipient outcomes.</summary>
    public const int SendAccepted = -2004;

    /// <summary>A named refusal inside the -2004 send-result envelope.</summary>
    public const int SendRecipientRejected = -2002;

    public sealed record SendRequest(IReadOnlyList<int> Recipients, string Subject, string Body);

    /// <summary>Read the send payload after its request id, without partial delivery.</summary>
    public static bool TryReadSend(ref NetworkPacketReader reader, out SendRequest? request,
        out int recipientCount)
    {
        request = null;
        recipientCount = 0;
        if (!reader.TryReadInt32(out _) || !reader.TryReadByte(out var count))
            return false;
        recipientCount = count;
        if (count is < 1 or > OutboxRecipients)
            return false;
        var recipients = new int[count];
        for (var index = 0; index < count; index++)
        {
            if (!reader.TryReadInt32(out var id) || id <= 0 ||
                Array.IndexOf(recipients, id, 0, index) >= 0)
                return false;
            recipients[index] = id;
        }
        if (!reader.TryReadNullTerminatedUtf8(SubjectLength, out var subject) ||
            !reader.TryReadUInt16(out _) ||
            !reader.TryReadUInt16(out var bodyLength) || bodyLength > BodyTextLength ||
            bodyLength != reader.Remaining || !reader.TryReadBytes(bodyLength, out var body))
            return false;
        request = new SendRequest(recipients, subject, System.Text.Encoding.UTF8.GetString(body));
        return true;
    }

    /// <summary><c>16:8</c>, the answer to Send.</summary>
    public static byte[] BuildSendResult(int requestId, int recipients, bool accepted = true)
    {
        var count = Math.Clamp(recipients, 0, OutboxRecipients);
        if (!accepted && count == 0)
            throw new ArgumentOutOfRangeException(nameof(recipients),
                "A refused send requires at least one per-recipient failure status.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.MailSend);
        writer.WriteInt32(requestId);
        writer.WriteInt32(SendAccepted);
        writer.WriteByte((byte)count);
        for (var index = 0; index < count; index++)
            writer.WriteInt32(accepted ? 0 : SendRecipientRejected);
        return writer.ToArray();
    }

    /// <summary>The answer to <c>16:17</c>, the second request the Inbox makes once it has its list.</summary>
    public static byte[] BuildPanelResult(int requestId, int result = 0)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.ScenePanelResult);
        writer.WriteInt32(requestId);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(
        GameOpcode opcode,
        int requestId,
        int count,
        int capacity)
    {
        if (count < 0 || count > capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                $"The client refuses more than {capacity} rows on {opcode}.");
        }
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16((ushort)count);
        return writer;
    }

    private static void WriteText(NetworkPacketWriter writer, string value, int limit)
    {
        writer.WriteBytes(Clamp(value, limit - 1));
        writer.WriteByte(0);
    }

    internal static bool FitsText(string value, int limit)
        => value is not null && System.Text.Encoding.UTF8.GetByteCount(value) <= limit;

    private static byte[] Clamp(string value, int limit)
    {
        var bytes = new byte[limit];
        System.Text.Encoding.UTF8.GetEncoder().Convert(
            (value ?? string.Empty).AsSpan(), bytes.AsSpan(), true,
            out _, out var written, out _);
        Array.Resize(ref bytes, written);
        return bytes;
    }
}
