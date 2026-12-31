using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>The text the client puts after a player's name for the character's origin (the home region of the creation screen).</summary>
public static class OriginSuffix
{
    /// <summary>The handle of origin 0's text; origin n is this + n.</summary>
    public const int TextHandle = 0x1804E0;

    /// <summary>The message that joins the name and the text: table 18, index 271.</summary>
    public const int FormatHandle = 0x1200EB;

    /// <summary>The bytes of a 03:0F name the server writes.</summary>
    public const int NameBytes = 30;

    private static readonly string[] Creation =
    [
        "DH1", "JQ1", "JY1", "YM1", "BP1", "LX1", "ZY1", "WW1", "TY1", "MC1",
        "BH1", "BH2", "DL1", "JC1", "TS1", "AD1", "HN1", "HD1", "HN2", "DJ1",
        "LX2", "LX3", "WD1", "CA1", "LY1", "XC1", "CL1", "PG1", "DH2", "ZT1",
        "YP1", "HZ1", "SY1", "XY1", "YC1", "RN1", "JJ1", "JY2", "NA1", "CD1",
        "BX1", "YA1", "JL1", "JX1", "LJ1", "CS1", "WU1", "JN1", "WL1", "CS2",
        "YZ1", "HJ1", "YC2", "YN1", "GL1", "LL1", "NH1", "LL2", "JZ1",
    ];

    /// <summary>The texts of origins 130..140 (table 24, indices 1426..1436); no creation cell offers them.</summary>
    private static readonly string[] Upper = ["ZH1", "WY1", "FF1", "NY1", "BA1", "JL2", "HJ2", "MZ1", "YY1", "NZ1", "HB1"];

    /// <summary>The last origin of <see cref="Creation"/>.</summary>
    private const int CreationLast = 59;

    /// <summary>The first and last origin of <see cref="Upper"/>.</summary>
    private const int UpperFirst = 130, UpperLast = 140;

    private static volatile OriginSuffixTestingRule _rule = OriginSuffixTestingRule.Fixed;

    public static OriginSuffixTestingRule Rule => _rule;

    /// <summary>True under <see cref="OriginSuffixTestingRule.Origin"/>.</summary>
    public static bool Active => _rule == OriginSuffixTestingRule.Origin;

    public static void Use(OriginSuffixTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.originSuffix has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    /// <summary>Every origin whose table-24 text is not "???": 1..59 and 130..140.</summary>
    public static IEnumerable<int> Origins =>
        Enumerable.Range(1, CreationLast).Concat(Enumerable.Range(UpperFirst, UpperLast - UpperFirst + 1));

    public static string? TextFor(int origin) => origin switch
    {
        >= 1 and <= CreationLast => Creation[origin - 1],
        >= UpperFirst and <= UpperLast => Upper[origin - UpperFirst],
        _ => null,
    };

    public static string Fixed(string name, int serverId) => $"{name}.DH{Math.Max(1, serverId)}";

    public static string Qualified(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return Qualified(Login.CharacterNames.Wire(character.Name), character.Origin, character.ServerId);
    }

    public static string Qualified(string name, int origin, int serverId) =>
        TextFor(origin) is { } text ? $"{name}.{text}" : Fixed(name, serverId);

    public static bool IsQualified(ReadOnlySpan<byte> wireName, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = Login.CharacterNames.Wire(name);
        foreach (var origin in Origins)
        {
            var bytes = Encoding.UTF8.GetBytes(Qualified(name, origin, 0));
            if (wireName.SequenceEqual(bytes.AsSpan(0, Math.Min(NameBytes, bytes.Length))))
                return true;
        }
        return false;
    }
}
