using System.Collections.Concurrent;

namespace Legacy.Server.Game;

/// <summary>What the Desk shows.</summary>
public static class MailBox
{
    private static readonly ConcurrentDictionary<int, Mailbox> Boxes = new();
    private static int _nextId;

    private sealed class Mailbox
    {
        public readonly List<MailWireCodec.MailMessage> Received = [];
        public readonly List<MailWireCodec.MailMessage> Sent = [];
    }

    /// <summary>Mail this character has received, newest first.</summary>
    public static IReadOnlyList<MailWireCodec.MailMessage> Inbox(int characterId)
    {
        lock (Boxes)
        {
            return Boxes.TryGetValue(characterId, out var box)
                ? box.Received.ToArray()
                : [];
        }
    }

    /// <summary>Mail this character has sent, newest first.</summary>
    public static IReadOnlyList<MailWireCodec.MailMessage> Outbox(int characterId)
    {
        lock (Boxes)
        {
            return Boxes.TryGetValue(characterId, out var box)
                ? box.Sent.ToArray()
                : [];
        }
    }

    /// <summary>
    /// The message behind an id the client asked to open, looked up in this character's own two lists so one player can never read
    /// another's mail by naming an id.
    /// </summary>
    public static MailWireCodec.MailMessage? Find(int characterId, int messageId)
    {
        lock (Boxes)
        {
            if (!Boxes.TryGetValue(characterId, out var box))
                return null;
            for (var index = 0; index < box.Received.Count; index++)
            {
                if (box.Received[index].Id != messageId)
                    continue;
                var read = box.Received[index] with { Unread = false };
                box.Received[index] = read;
                return read;
            }
            return box.Sent.FirstOrDefault(message => message.Id == messageId);
        }
    }

    /// <summary>Who this character may write to.</summary>
    public static IReadOnlyList<MailWireCodec.MailRecipient> Recipients(
        IReadOnlyList<Domain.Character> characters)
    {
        var list = new List<MailWireCodec.MailRecipient>();
        foreach (var character in characters)
        {
            if (character.Id == 0 || list.Count == MailWireCodec.RecipientCapacity)
                continue;
            list.Add(new MailWireCodec.MailRecipient(
                character.Id, character.Name, 0, 0, 0, 0));
        }
        return list;
    }

    /// <summary>Throws one message away, in this character's own two lists only.</summary>
    public static bool Discard(int characterId, int messageId)
    {
        lock (Boxes)
        {
            if (!Boxes.TryGetValue(characterId, out var box))
                return false;
            return box.Received.RemoveAll(message => message.Id == messageId) > 0
                | box.Sent.RemoveAll(message => message.Id == messageId) > 0;
        }
    }

    /// <summary>Files one message: a line in the sender's Outbox and a line in each recipient's Inbox, marked unread.</summary>
    public static bool Deliver(
        int fromCharacterId,
        string fromName,
        IReadOnlyList<(int Id, string Name)> recipients,
        string subject,
        string body)
    {
        if (fromCharacterId <= 0 || recipients.Count is < 1 or > MailWireCodec.OutboxRecipients ||
            !MailWireCodec.FitsText(fromName, MailWireCodec.NameLength - 1) ||
            !MailWireCodec.FitsText(subject, MailWireCodec.SubjectLength - 1) ||
            !MailWireCodec.FitsText(body, MailWireCodec.BodyTextLength))
            return false;
        for (var index = 0; index < recipients.Count; index++)
        {
            if (recipients[index].Id <= 0 ||
                !MailWireCodec.FitsText(recipients[index].Name, MailWireCodec.NameLength - 1))
                return false;
            for (var previous = 0; previous < index; previous++)
                if (recipients[previous].Id == recipients[index].Id)
                    return false;
        }
        lock (Boxes)
        {
            if (_nextId == int.MaxValue ||
                (Boxes.TryGetValue(fromCharacterId, out var sender) &&
                 sender.Sent.Count >= MailWireCodec.ListCapacity))
                return false;
            foreach (var recipient in recipients)
                if (Boxes.TryGetValue(recipient.Id, out var box) &&
                    box.Received.Count >= MailWireCodec.ListCapacity)
                    return false;

            var id = ++_nextId;
            var names = recipients.Select(recipient => recipient.Name).ToArray();
            var sent = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Boxes.GetOrAdd(fromCharacterId, _ => new Mailbox())
                .Sent.Insert(0, new MailWireCodec.MailMessage(
                    id, fromName, names, subject, body)
                {
                    Sent = sent,
                    SenderId = fromCharacterId
                });
            foreach (var recipient in recipients)
            {
                Boxes.GetOrAdd(recipient.Id, _ => new Mailbox())
                    .Received.Insert(0, new MailWireCodec.MailMessage(
                        id, fromName, names, subject, body)
                    {
                        Unread = true,
                        Sent = sent,
                        SenderId = fromCharacterId
                    });
            }
            return true;
        }
    }
}
