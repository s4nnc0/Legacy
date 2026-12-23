using Legacy.Server.Configuration;

namespace Legacy.Server.Battle.Split;

public static class PveRules
{
    /// <summary>Where the Campaign battles run.</summary>
    public static BattleProcessPveTestingRule Rule { get; private set; } = BattleProcessPveTestingRule.InProcess;

    /// <summary>How long a pending Results waits.</summary>
    public static CampaignResultsTestingRule Results { get; private set; } = CampaignResultsTestingRule.Latest;

    /// <summary>Checks and sets both rules.</summary>
    public static void Use(TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(testing);
        var town = !BattleRoleOps.Active;
        Check(testing, town);
        Rule = testing.BattleProcessPve;
        Results = testing.CampaignResults;
        if (town && Results == CampaignResultsTestingRule.BoundToReturn)
            PveResultsSweep.Start();
        else
            PveResultsSweep.Stop();
    }

    /// <summary>The checks of <see cref="Use"/>; <paramref name="town"/> also asks for the result journal.</summary>
    internal static void Check(TestingOptions testing, bool town)
    {
        ArgumentNullException.ThrowIfNull(testing);
        if (!Enum.IsDefined(testing.BattleProcessPve))
            throw new InvalidDataException($"testing.battleProcessPve must be inProcess or separate; the configuration gives {testing.BattleProcessPve:D}.");
        if (!Enum.IsDefined(testing.CampaignResults))
            throw new InvalidDataException($"testing.campaignResults must be latest or boundToReturn; the configuration gives {testing.CampaignResults:D}.");
        if (testing.BattleProcessPve != BattleProcessPveTestingRule.Separate)
            return;
        if (testing.BattleProcess != BattleProcessTestingRule.Separate)
            throw new InvalidDataException("testing.battleProcessPve separate needs testing.battleProcess separate (a Campaign battle goes " +
                $"to the Battle process over its link); the configuration gives {testing.BattleProcess}.");
        if (testing.CampaignResults != CampaignResultsTestingRule.BoundToReturn)
            throw new InvalidDataException("testing.campaignResults must be boundToReturn under testing.battleProcessPve separate (a " +
                "Campaign result armed from the Battle process ends a stale Arena one of the same character and expires with its " +
                $"return); the configuration gives {testing.CampaignResults}.");
        if (town && (testing.Persistence & PersistenceTestingRule.Journal) == 0)
            throw new InvalidDataException("testing.persistence must hold journal under testing.battleProcessPve separate (the town " +
                "records a Campaign battle of the Battle process once, keyed by the town process that launched it); the " +
                $"configuration gives {testing.Persistence}.");
    }

    /// <summary>The start line of both rules, in the words of this process's role.</summary>
    public static string StartLine() => StartLine(town: !BattleRoleOps.Active);

    /// <summary>The start line of both rules; the Battle process places nothing and keeps no pending Results.</summary>
    internal static string StartLine(bool town) => town ? TownLine() :
        $"Campaign battles: {Word(Rule)} (" + (Rule == BattleProcessPveTestingRule.Separate
            ? "this process takes the Campaign battles the town places here over the link; the town decides each one at the end of " +
              "its countdown"
            : "every Campaign battle runs in the town; this process takes none") +
        $"); Campaign results: {Word(Results)} (the pending Results are the town's; this process keeps none).";

    private static string TownLine() =>
        $"Campaign battles: {Word(Rule)} (" + (Rule == BattleProcessPveTestingRule.Separate
            ? "a confirmed Campaign room's battle goes to the Battle process when the link is in mode Place and healthy; one decision " +
              "at the end of the ten-second countdown sends 6C01 with its public port, else with battle.port and the town's own lease"
            : "every Campaign battle runs in this process on battle.port") +
        $"); Campaign results: {Word(Results)} (" + (Results == CampaignResultsTestingRule.BoundToReturn
            ? $"a newer pending Results of the other kind for the same character ends a pending one, and one still pending " +
              $"{PveResultsSweep.Life.TotalMinutes:0} min after it was armed is dropped; each with a warning"
            : "one pending Results per character, the latest wins, none expires") + ").";

    private static string Word(BattleProcessPveTestingRule rule) => rule == BattleProcessPveTestingRule.Separate ? "separate" : "inProcess";

    private static string Word(CampaignResultsTestingRule rule) => rule == CampaignResultsTestingRule.BoundToReturn ? "boundToReturn" : "latest";
}
