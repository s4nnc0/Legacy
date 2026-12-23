using Legacy.Server.Configuration;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

public static class ScenarioPvpEntries
{
    private static ScenarioPvpEntriesTestingRule _rule = ScenarioPvpEntriesTestingRule.Closed;

    /// <summary>The rule (set once at start, in the town and in the Battle process).</summary>
    public static void Use(ScenarioPvpEntriesTestingRule rule) =>
        _rule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.scenarioPvpEntries must be closed, mock, melee or all.");

    public static ScenarioPvpEntriesTestingRule Rule => _rule;

    public static bool Names(ScenarioPvpEntriesTestingRule rule, ushort task) => rule switch
    {
        ScenarioPvpEntriesTestingRule.Mock => task == CityNpcMenus.MockBattle,
        ScenarioPvpEntriesTestingRule.Melee => task is CityNpcMenus.MockBattle or CityNpcMenus.Melee or CityNpcMenus.QuickMelee,
        ScenarioPvpEntriesTestingRule.All => task is CityNpcMenus.MockBattle or CityNpcMenus.Melee or CityNpcMenus.QuickMelee or CityNpcMenus.Arena,
        _ => false,
    };

    public static bool Closes(ushort task, IGameRepository repository, GameSessionContext session)
    {
        if (_rule == ScenarioPvpEntriesTestingRule.Closed || !ScenarioClosedEntries.Closes(task))
            return ScenarioClosedEntries.Closes(task);
        return !Names(_rule, task) || !FirstBattleReport.PastFirstBattle(repository, session);
    }

    /// <summary>The start line, or null under closed (no line).</summary>
    public static string? StartLine(ScenarioPvpEntriesTestingRule rule) => rule switch
    {
        ScenarioPvpEntriesTestingRule.Closed => null,
        _ => $"Scenario PvP entries: {rule} (after the First Battle a character of scenario 10 opens " + rule switch
        {
            ScenarioPvpEntriesTestingRule.Mock => "the Clerk's Mock Battle",
            ScenarioPvpEntriesTestingRule.Melee => "the Clerk's Mock Battle, the Marshal's Melee and the Melee Receptionist's Quick Melee",
            _ => "the Clerk's Mock Battle, the Marshal's Melee, the Melee Receptionist's Quick Melee and the Sergeant's Arena",
        } + "; before it, and the Campaign always, the menu's native refusal).",
    };
}
