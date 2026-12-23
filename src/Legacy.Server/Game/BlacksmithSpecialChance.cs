using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>testing.specialChance: how often the Blacksmith's Temper grants a special upgrade.</summary>
public static class BlacksmithSpecialChance
{
    private static SpecialChanceTestingRule _rule = SpecialChanceTestingRule.Retail;
    private static Func<int, int>? _replaced;

    /// <summary>The roll under <see cref="SpecialChanceTestingRule.Always"/>: 0 for every bound.</summary>
    internal static Func<int, int> AlwaysRoll { get; } = _ => 0;

    public static SpecialChanceTestingRule Rule => _rule;

    /// <summary>The rule of every Temper afterwards (set once at start, after <see cref="CityBlacksmith.Use"/>).</summary>
    public static void Use(SpecialChanceTestingRule rule, BlacksmithTestingRule blacksmith)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.specialChance must be retail or always.");
        if (rule == SpecialChanceTestingRule.Always && !blacksmith.HasFlag(BlacksmithTestingRule.Specials))
            throw new InvalidDataException("testing.specialChance always needs testing.blacksmith with specials (\"temper, specials\").");
        if (rule == SpecialChanceTestingRule.Always)
        {
            if (!ReferenceEquals(CityBlacksmith.SpecialRoll, AlwaysRoll))
                _replaced = CityBlacksmith.SpecialRoll;
            CityBlacksmith.SpecialRoll = AlwaysRoll;
        }
        else
        {
            if (ReferenceEquals(CityBlacksmith.SpecialRoll, AlwaysRoll))
                CityBlacksmith.SpecialRoll = _replaced ?? (bound => Random.Shared.Next(bound));
            _replaced = null;
        }
        _rule = rule;
    }

    /// <summary>The start line of testing.specialChance.</summary>
    public static string StartLine(SpecialChanceTestingRule rule, BlacksmithTestingRule blacksmith) =>
        "Blacksmith special chance: " + (rule == SpecialChanceTestingRule.Always
            ? "always (every Temper of a stat below 4 blue bars grants a special upgrade: the result's special byte is 1 and the " +
              "client says \"A special upgrade has been granted.\" each time; a stat at 4 bars gets none, the Weapon Info draws " +
              "at most 4; the 15/226 of the Blacksmith line does not apply; the bars are shown only, neither the battle nor the " +
              "Weapon Info's ( n ) reads them)."
            : blacksmith.HasFlag(BlacksmithTestingRule.Specials)
                ? $"retail (a Temper of a stat below 4 blue bars grants a special upgrade when a roll out of {CityBlacksmith.SpecialRange} " +
                  $"is below {CityBlacksmith.SpecialChance})."
                : "retail (no effect: testing.blacksmith has no specials, so no Temper grants a blue bar).");
}
