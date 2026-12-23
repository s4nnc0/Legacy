using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>
/// Header byte 0 of a Mock Battle's 13:02 under testing.mockResults retail (<see cref="MockResultsTestingRule"/>): the battle mode itself,
/// 0, so the Results application takes its Mock path.
/// </summary>
public static partial class ArenaResultsProtocol
{
    /// <summary>Header byte 0 of a Mock Battle under retail (the Results application's mode 0).</summary>
    public const byte MockResultsMode = 0;

    private static MockResultsTestingRule _mockResults = MockResultsTestingRule.Battle;

    /// <summary>The rule (set once at start, in the town and in the Battle process).</summary>
    public static void UseMockResults(MockResultsTestingRule rule) =>
        _mockResults = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.mockResults must be battle or retail.");

    public static MockResultsTestingRule MockResults => _mockResults;

    /// <summary>Under retail, header byte 0 of a Mock Battle's blob = 0; otherwise nothing changes.</summary>
    private static void ApplyMockResults(byte[] blob, ArenaBattleResult result)
    {
        if (_mockResults == MockResultsTestingRule.Retail && result.Mode == PvpKind.Mock.BattleMode)
            blob[0] = MockResultsMode;
    }

    /// <summary>The start line, or null under battle (no line).</summary>
    public static string? MockResultsStartLine(MockResultsTestingRule rule) => rule == MockResultsTestingRule.Battle ? null :
        "Mock Results: retail (a Mock Battle's 13:02 header byte 0 = 0: the Honor cells read \"--(----)\").";
}
