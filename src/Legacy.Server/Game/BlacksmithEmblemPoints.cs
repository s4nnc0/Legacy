using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>
/// testing.emblemPoints: what <see cref="BlacksmithModify"/> saves of a copy's modification points after an Emblem (kind 2).
/// </summary>
public static class BlacksmithEmblemPoints
{
    private static EmblemPointsTestingRule _rule = EmblemPointsTestingRule.Retail;

    public static EmblemPointsTestingRule Rule => _rule;

    public static bool Free => _rule is EmblemPointsTestingRule.Free or EmblemPointsTestingRule.Unrestricted;

    public static bool Unrestricted => _rule == EmblemPointsTestingRule.Unrestricted;

    /// <summary>The rule of every Modify afterwards (set once at start).</summary>
    public static void Use(EmblemPointsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.emblemPoints must be retail, free or unrestricted; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>Whether a modification of this kind keeps the copy's used points: an Emblem under free.</summary>
    public static bool Keeps(uint kind) => Free && kind == BlacksmithModifyWireCodec.KindEmblem;

    /// <summary>Only Emblem bypasses the server's available-points requirement.</summary>
    public static bool IgnoresPointRequirement(uint kind) => Unrestricted && kind == BlacksmithModifyWireCodec.KindEmblem;

    /// <summary>Modify-list presentation only.</summary>
    public static WeaponInstance ForModifyList(WeaponInstance shown)
    {
        if (!Unrestricted || shown.IsLocked || shown.EarnedModificationPoints - shown.UsedModificationPoints >= 2)
            return shown;
        var used = (byte)Math.Min((int)shown.UsedModificationPoints, WeaponInstance.MaximumUsedModificationPoints - 2);
        var usage = (byte)Math.Max((int)shown.Usage, (used + 2) * WeaponUsageRule.UsagePerPoint);
        return shown with { UsedModificationPoints = used, Usage = usage };
    }

    /// <summary>The start line of testing.emblemPoints.</summary>
    public static string StartLine(EmblemPointsTestingRule rule, BlacksmithTestingRule blacksmith) =>
        "Blacksmith emblem points: " + (rule == EmblemPointsTestingRule.Unrestricted
            ? blacksmith.HasFlag(BlacksmithTestingRule.Modify)
                ? "unrestricted (Emblem needs and spends zero modification points, even on fully modified copies; " +
                  "Modify lists show temporary headroom, other modification kinds use the actual saved points)."
                : "unrestricted (no effect: testing.blacksmith has no modify)."
            : rule == EmblemPointsTestingRule.Free
            ? blacksmith.HasFlag(BlacksmithTestingRule.Modify)
                ? "free (Modify ▸ Emblem keeps the copy's used modification points and its saved usage, so a weapon's emblems change " +
                  "as often as wanted; an Emblem still needs 2 points left of usage / 51, as the client's menu shows; Max Temper, " +
                  "Basic and Increase Value use their points)."
                : "free (no effect: testing.blacksmith has no modify, so no Modify row answers)."
            : "retail (an Emblem uses 2 modification points of usage / 51).");
}
