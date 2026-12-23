using System.Text;
using System.Text.Json.Serialization;

namespace Legacy.Server.Domain;

/// <summary>
/// The Communication Settings of a character, the fields of the client's block of 442 bytes that a player can set: the flags, Contact, the
/// Time Zone, the weapon and three texts.
/// </summary>
public sealed record CommunicationValues(byte Flags, byte Contact, byte TimeZone, ushort Weapon, string SelfIntroduction,
    string InviteMessage, string FriendMessage)
{
    /// <summary>The flags of +0: bit 0 Away, bit 1 Invite Request, bit 5 Friend Request.</summary>
    public const byte AwayFlag = 0x01, InviteFlag = 0x02, FriendRequestFlag = 0x20;

    /// <summary>The flags kept; bit 4 (Grand Master) never is.</summary>
    public const byte FlagMask = AwayFlag | InviteFlag | FriendRequestFlag;

    /// <summary>Contact, +1: Receive All, Group, Friend, Nothing.</summary>
    public const byte ReceiveAll = 0, Group = 1, Friend = 2, Nothing = 3;

    /// <summary>The last Time Zone of the window (0..6).</summary>
    public const byte LastTimeZone = 6;

    /// <summary>The bytes of the Self-Introduction (+2, 253 with its NUL) and of the messages.</summary>
    public const int IntroductionBytes = 252, MessageBytes = 60;

    /// <summary>The settings of a character that saved none: every value 0, every text empty.</summary>
    public static CommunicationValues Default { get; } = new(0, ReceiveAll, 0, 0, "", "", "");

    [JsonIgnore]
    public bool Away => (Flags & AwayFlag) != 0;

    [JsonIgnore]
    public bool Invite => (Flags & InviteFlag) != 0;

    /// <summary>Whether the window offers the weapon id: the real weapons of 1..432.</summary>
    public static bool Offers(int weapon) => weapon is >= 1 and <= 306 or >= 313 and <= 366;

    /// <summary>
    /// The same settings with every value one the client can hold: unknown flags off, any other value out of range 0, the texts cleaned.
    /// </summary>
    public CommunicationValues Checked() => new((byte)(Flags & FlagMask), Contact <= Nothing ? Contact : ReceiveAll,
        TimeZone <= LastTimeZone ? TimeZone : (byte)0, Offers(Weapon) ? Weapon : (ushort)0,
        CommunicationText.Clean(SelfIntroduction, IntroductionBytes, lines: true), CommunicationText.Clean(InviteMessage, MessageBytes),
        CommunicationText.Clean(FriendMessage, MessageBytes));
}

/// <summary>A text a player wrote, for another player's window.</summary>
public static class CommunicationText
{
    /// <summary>
    /// The text of a field: the characters up to its first NUL, a byte sequence that is no UTF-8 left out, at most <paramref name="limit"/>
    /// bytes.
    /// </summary>
    public static string Read(ReadOnlySpan<byte> field, int limit, bool lines = false)
    {
        var end = field.IndexOf((byte)0);
        if (end >= 0)
            field = field[..end];
        var text = new StringBuilder();
        var bytes = 0;
        while (field.Length > 0)
        {
            var status = Rune.DecodeFromUtf8(field, out var rune, out var consumed);
            field = field[Math.Max(1, consumed)..];
            if (status != System.Buffers.OperationStatus.Done || IsControl(rune.Value) && !(lines && rune.Value == '\n'))
                continue;
            if (bytes + rune.Utf8SequenceLength > limit)
                break;
            bytes += rune.Utf8SequenceLength;
            text.Append(rune.ToString());
        }
        return text.ToString();
    }

    /// <summary>The same rule on a text kept as characters; null is empty.</summary>
    public static string Clean(string? text, int limit, bool lines = false) =>
        string.IsNullOrEmpty(text) ? "" : Read(Encoding.UTF8.GetBytes(WithoutLoneSurrogates(text)), limit, lines);

    /// <summary>The bytes of a cleaned text, without a NUL.</summary>
    public static byte[] Bytes(string? text, int limit, bool lines = false) => Encoding.UTF8.GetBytes(Clean(text, limit, lines));

    private static bool IsControl(int value) => value is < 0x20 or 0x7F;

    /// <summary>A half of a surrogate pair is no character; the encoder would write a replacement for it.</summary>
    private static string WithoutLoneSurrogates(string text)
    {
        var kept = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length; at++)
        {
            if (char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
                kept.Append(text[at]).Append(text[++at]);
            else if (!char.IsSurrogate(text[at]))
                kept.Append(text[at]);
        }
        return kept.ToString();
    }
}
