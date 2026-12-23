using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static OfficerDropTestingRule _officerDropRule = OfficerDropTestingRule.Buns;
    private static CaptainDropTestingRule _captainDropRule = CaptainDropTestingRule.Fifths;

    /// <summary>The rule of every match started afterwards (testing.officerDrop, set once at start).</summary>
    public static void UseOfficerDropRule(OfficerDropTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.officerDrop must be buns or doubleBun.");
        _officerDropRule = rule;
    }

    /// <summary>The rule of every match started afterwards (testing.captainDrop, set once at start).</summary>
    public static void UseCaptainDropRule(CaptainDropTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.captainDrop must be fifths, rareBuns, rareBuns13 or rareBuns9.");
        _captainDropRule = rule;
    }

    public static OfficerDropTestingRule OfficerDropRule => _officerDropRule;

    public static CaptainDropTestingRule CaptainDropRule => _captainDropRule;

    private readonly OfficerDropTestingRule _officerDrop = _officerDropRule;
    private readonly CaptainDropTestingRule _captainDrop = _captainDropRule;

    /// <summary><see cref="CaptainDropTestingRule.RareBuns"/>: one roll of 50 per field captain felled.</summary>
    public const int RareBunRoll = 50;

    /// <summary>The flasks of the roll of 50: 3 in 5, the same share as <see cref="CampaignBattleRuntime.CaptainFlasks"/> of 5.</summary>
    public const int RareBunFlasks = 30;

    /// <summary>The meat buns of the roll of 50 (2 %); the rest drop nothing.</summary>
    public const int RareBuns = 1;

    /// <summary><see cref="CaptainDropTestingRule.RareBuns13"/>: one roll of 100 per field captain felled.</summary>
    public const int RareBuns13Roll = 100;

    /// <summary>The flasks of the roll of 100 (70 %).</summary>
    public const int RareBuns13Flasks = 70;

    /// <summary>The meat buns of the roll of 100 (13 %); the other 17 drop nothing.</summary>
    public const int RareBuns13Buns = 13;

    /// <summary>Lower healing chance under rareBuns9; the flask chance is unchanged.</summary>
    public const int RareBuns9Buns = 9;

    private bool RareBunCaptain(ArenaNpcField.NpcFall fallen) =>
        _captainDrop is CaptainDropTestingRule.RareBuns or CaptainDropTestingRule.RareBuns13 or CaptainDropTestingRule.RareBuns9 &&
        fallen.Source.Role == CampaignUnitRole.Soldier && fallen.Leader && fallen.Source.Base < 0;

    /// <summary>The field captain's one roll.</summary>
    private byte RareBunDrop()
    {
        if (_captainDrop is CaptainDropTestingRule.RareBuns13 or CaptainDropTestingRule.RareBuns9)
        {
            var hundred = Roll(RareBuns13Roll);
            var buns = _captainDrop == CaptainDropTestingRule.RareBuns9 ? RareBuns9Buns : RareBuns13Buns;
            return hundred < RareBuns13Flasks ? CampaignBattleRuntime.FlaskKind
                : hundred < RareBuns13Flasks + buns ? CampaignBattleRuntime.BunKind : (byte)0;
        }
        var roll = Roll(RareBunRoll);
        return roll < RareBunFlasks ? CampaignBattleRuntime.FlaskKind
            : roll < RareBunFlasks + RareBuns ? CampaignBattleRuntime.BunKind : (byte)0;
    }

    /// <summary>Under DoubleBun: the drop is an officer's two meat buns (no chest), which become one kind 24 (+100) at the place.</summary>
    private bool DoubleBunFor(byte kind, int buns) => _officerDrop == OfficerDropTestingRule.DoubleBun && kind == 0 && buns == 2;

    /// <summary>The start line of testing.officerDrop.</summary>
    public static string OfficerDropStartLine(OfficerDropTestingRule rule) =>
        $"Field officer's drop: {rule} (" + (rule == OfficerDropTestingRule.DoubleBun
            ? "one double steamed bun (kind 24, +100) at the place where two meat buns fell: a field officer without a chest, the " +
              "neutral named officers too, and the second supply officer without a chest under supplyDrop chests; chests unchanged"
            : "two meat buns (kind 18, +50 each) 40 units left and right of the place, or the chest it was drawn for") + ").";

    /// <summary>The start line of testing.captainDrop.</summary>
    public static string CaptainDropStartLine(CaptainDropTestingRule rule) =>
        $"Field captain's drop: {rule} (" + (rule == CaptainDropTestingRule.RareBuns9
            ? $"one roll of {RareBuns13Roll}: {RareBuns13Flasks} a flask, {RareBuns9Buns} a meat bun, " +
              $"{RareBuns13Roll - RareBuns13Flasks - RareBuns9Buns} nothing"
            : rule == CaptainDropTestingRule.RareBuns13
            ? $"one roll of {RareBuns13Roll}: {RareBuns13Flasks} a flask, {RareBuns13Buns} a meat bun, " +
              $"{RareBuns13Roll - RareBuns13Flasks - RareBuns13Buns} nothing"
            : rule == CaptainDropTestingRule.RareBuns
            ? $"one roll of {RareBunRoll}: {RareBunFlasks} a flask, {RareBuns} a meat bun, {RareBunRoll - RareBunFlasks - RareBuns} nothing"
            : $"one roll of {CampaignBattleRuntime.CaptainRoll}: {CampaignBattleRuntime.CaptainFlasks} a flask, " +
              $"{CampaignBattleRuntime.CaptainBuns} a meat bun, " +
              $"{CampaignBattleRuntime.CaptainRoll - CampaignBattleRuntime.CaptainFlasks - CampaignBattleRuntime.CaptainBuns} nothing") +
        "; members and the captains inside a base drop nothing).";
}
