using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The level of a vorpal hit (<see cref="VorpalLevelsTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static VorpalLevelsTestingRule _vorpalLevelsRule = VorpalLevelsTestingRule.Orb;

    /// <summary>The rule of every vorpal hit afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseVorpalLevelsRule(VorpalLevelsTestingRule rule) =>
        _vorpalLevelsRule = Enum.IsDefined(rule) ? rule : throw new InvalidDataException("testing.vorpalLevels must be orb or sum.");

    public static VorpalLevelsTestingRule VorpalLevelsRule => _vorpalLevelsRule;

    internal static bool VorpalLevelsSum => _vorpalLevelsRule == VorpalLevelsTestingRule.Sum;

    /// <summary>The start line of testing.vorpalLevels.</summary>
    public static string VorpalLevelsStartLine(VorpalLevelsTestingRule rule) =>
        $"Vorpal levels: {rule} (" + (rule == VorpalLevelsTestingRule.Sum
            ? "a vorpal hit's levels add up as for the other elements: the vorpal orb's 1 or 2, one for the attacker's own vorpal " +
              "base with an urn standing (whatever the orb), one for Stream, one for a vorpal weapon; a move's own vorpal starts at 0; " +
              "the minimum stays 15 + 5 per level: the Vorpal Orb in the own vorpal base 25, the True Vorpal Orb 30, the base alone " +
              "20, a vorpal imbue alone 5"
            : "the level of the one source that gave the hit its vorpal: the vorpal orb's, else 1 for the attacker's own vorpal base " +
              "without an orb, else 0 for a move's own vorpal; then one for Stream and one for a vorpal weapon; the minimum is " +
              "15 + 5 per level") + ").";
}
