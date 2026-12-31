using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Login;

/// <summary><see cref="CharacterNamesTestingRule"/>: the client's own limits of a character's name.</summary>
public static class CharacterNames
{
    /// <summary>The letters of a name, UTF-16 units.</summary>
    public const int Letters = 10;

    /// <summary>The glyphs of font 1 outside 0x21..0x7E.</summary>
    public const string OtherLetters = "\u00A9\u00D7\u2026\u2460\u25B3\u25CB\u25CE\uFF5E";

    private static readonly FaultLineBudget Budget = new(1, TimeSpan.FromSeconds(1));

    private static volatile CharacterNamesTestingRule _rule = CharacterNamesTestingRule.Bytes30;

    /// <summary>The rule of every request and packet afterwards (testing.characterNames, set once at start in both roles).</summary>
    public static CharacterNamesTestingRule Rule => _rule;

    /// <summary>The hooks' test: false under bytes30.</summary>
    public static bool On => _rule != CharacterNamesTestingRule.Bytes30;

    /// <summary>The warning lines of the refused names.</summary>
    internal static FaultLineBudget Lines => Budget;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CharacterNamesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.characterNames must be bytes30 or client10; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.characterNames.</summary>
    public static string StartLine() => $"Character names: {_rule} (" + (On
        ? $"1..{Letters} letters of the client's font at 03:04 and 03:01, a refused name {SameName.NameRefused}; a longer stored name is sent cut " +
          $"to {Letters}, the stored row unchanged)."
        : "a name of 1..30 UTF-8 bytes at 03:04 and 03:01, sent whole).");

    /// <summary>
    /// Whether the client's creation screen lets <paramref name="name"/> through: 1..10 UTF-16 units, each a glyph of its font.
    /// </summary>
    public static bool IsRetail(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is < 1 or > Letters)
            return false;
        foreach (var letter in name)
            if (letter is not (>= '\u0021' and <= '\u007E') && !OtherLetters.Contains(letter))
                return false;
        return true;
    }

    /// <summary>
    /// What 03:04 and 03:01 refuse <paramref name="name"/> with before the storage is asked: -10310 for a name the client's own screen does
    /// not send, with one warning a second at most.
    /// </summary>
    public static int Refusal(LoginSessionContext session, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!On || IsRetail(name))
            return 0;
        if (Budget.Admit($"Login[{session.ConnectionId}] character name refused (Account: {session.AccountId}): {name.Length} letter(s), not 1..{Letters} " +
                         $"of the client's font; its creation screen sends no such name; answered {SameName.NameRefused}.") is { } line)
            ConsoleLog.Warning(line);
        return SameName.NameRefused;
    }

    /// <summary>
    /// The name a packet carries for a stored one: under client10 its first ten UTF-16 units, never half a surrogate pair.
    /// </summary>
    public static string Wire(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length <= Letters || !On ? name : Cut(name);
    }

    /// <summary>The first ten units of a longer name, nine when the tenth is the first half of a pair.</summary>
    private static string Cut(string name) =>
        name[..(char.IsHighSurrogate(name[Letters - 1]) ? Letters - 1 : Letters)];
}
