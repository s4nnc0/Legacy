using System.Buffers;
using System.Text;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

public static class LogEscape
{
    /// <summary>
    /// The characters written as an escape: U+0000..U+001F, U+007F..U+009F, U+200B..U+200F, U+2028..U+202E, U+2066..U+2069 and U+FEFF.
    /// </summary>
    private static readonly SearchValues<char> Escaped = SearchValues.Create(Characters());

    private static volatile LogEscapeTestingRule _rule = LogEscapeTestingRule.Off;

    public static LogEscapeTestingRule Rule => _rule;

    /// <summary>The first test of the hook in <see cref="ConsoleLog"/>: false under Off.</summary>
    public static bool Active => _rule == LogEscapeTestingRule.Control;

    /// <summary>The rule of every line written afterwards; a value outside the enum is refused.</summary>
    public static void Use(LogEscapeTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.logEscape must be off or control; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string StartLine(LogEscapeTestingRule rule) =>
        $"Log escape: {rule} (" + (rule == LogEscapeTestingRule.Control
            ? "a line's control characters, U+2028, U+2029, the zero-width and direction marks and U+FEFF are written as \\n, \\r, " +
              "\\t, \\xNN or \\uNNNN before it is logged, so a client's string (a name, a mail subject) cannot start a log line of " +
              "its own; every other character is kept"
            : "a line is written as given, a client's string in it included") + ").";

    public static string Apply(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var at = message.AsSpan().IndexOfAny(Escaped);
        if (at < 0)
            return message;
        var builder = new StringBuilder(message.Length + 16);
        builder.Append(message, 0, at);
        for (var index = at; index < message.Length; index++)
        {
            var character = message[index];
            if (!Escaped.Contains(character))
            {
                builder.Append(character);
                continue;
            }
            switch (character)
            {
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    builder.Append(character <= '\u00FF' ? $"\\x{(int)character:X2}" : $"\\u{(int)character:X4}");
                    break;
            }
        }
        return builder.ToString();
    }

    private static string Characters()
    {
        var characters = new StringBuilder();
        for (var character = '\u0000'; character <= '\u001F'; character++)
            characters.Append(character);
        for (var character = '\u007F'; character <= '\u009F'; character++)
            characters.Append(character);
        for (var character = '\u200B'; character <= '\u200F'; character++)
            characters.Append(character);
        for (var character = '\u2028'; character <= '\u202E'; character++)
            characters.Append(character);
        for (var character = '\u2066'; character <= '\u2069'; character++)
            characters.Append(character);
        characters.Append('\uFEFF');
        return characters.ToString();
    }
}
