using System.Text;
using Legacy.Server.Battle;

namespace Legacy.Server.Game;

/// <summary>The text of S2C event 50 for a tell from outside a battle.</summary>
public static class BattleTellText
{
    public const int Characters = 0x68;

    /// <summary>The lines one tell takes at most; what is left after them is shown as cut by <see cref="Cut"/>.</summary>
    public const int LinesPerTell = 2;

    /// <summary>The bytes of a name that stand in a line: the name field of a tell and the longest suffix.</summary>
    public const int LabelBytes = TownChat.NameBytes + 4;

    /// <summary>The end of a second line whose text goes on.</summary>
    public const string Cut = "...";

    public static IReadOnlyList<byte[]> Lines(ReadOnlySpan<byte> label, ReadOnlySpan<byte> text)
    {
        var head = $"[{Clean(label.Length <= LabelBytes ? label : label[..LabelBytes])}] ";
        var body = Clean(text);
        var lines = new List<byte[]>(LinesPerTell);
        while (true)
        {
            var taken = Math.Min(body.Length, Math.Max(0, Characters - head.Length));
            if (taken < body.Length && lines.Count == LinesPerTell - 1)
            {
                // The mark takes three characters of one byte each off the end of the last line.
                var short3 = Math.Max(0, taken - Cut.Length);
                lines.Add(Field(head + body[..short3] + Cut));
                return lines;
            }
            lines.Add(Field(head + body[..taken]));
            body = body[taken..];
            if (body.Length == 0)
                return lines;
        }
    }

    /// <summary>One field without a name.</summary>
    public static byte[] Field(string line)
    {
        var field = new byte[ArenaMatch.ChatBytes];
        Encoding.UTF8.GetBytes(line, field);
        return field;
    }

    /// <summary>The text of a C2S event 21 body: the bytes up to the first NUL.</summary>
    public static byte[] Of(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return (end < 0 ? field : field[..end]).ToArray();
    }

    private static string Clean(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length);
        while (!bytes.IsEmpty)
        {
            if (bytes[0] == 0)
                break;
            var whole = Rune.DecodeFromUtf8(bytes, out var rune, out var length) == System.Buffers.OperationStatus.Done;
            if (!whole || !rune.IsBmp)
                text.Append('?');
            else
                text.Append(Rune.IsControl(rune) ? ' ' : (char)rune.Value);
            bytes = bytes[length..];
        }
        return text.ToString();
    }
}
