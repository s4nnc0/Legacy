namespace Legacy.Server.Battle.Split;

/// <summary>Every <c>LEGACY_*</c> environment variable the server's code names, by who reads it.</summary>
public static class BattleKnobs
{
    /// <summary>Read by code the Battle process runs, with an effect on a battle.</summary>
    public static IReadOnlyList<string> Battle { get; } = [];

    /// <summary>Read only by the town's code.</summary>
    public static IReadOnlyList<string> GameOnly { get; } =
    [
        "LEGACY_LT", "LEGACY_LT9", "LEGACY_LTACT", "LEGACY_LTACT2", "LEGACY_LTACTSWEEP", "LEGACY_LTBODY", "LEGACY_LTBYEACT", "LEGACY_LTCHARFLAG",
        "LEGACY_LTCHARSWEEP", "LEGACY_LTCLASSSWEEP", "LEGACY_LTCLICK", "LEGACY_LTCLICKCMD", "LEGACY_LTDIALOGENTITY", "LEGACY_LTDISMOUNTMODE",
        "LEGACY_LTFACE", "LEGACY_LTFLAG2", "LEGACY_LTFLAGSWEEP", "LEGACY_LTFOLLOW", "LEGACY_LTGEAR", "LEGACY_LTHOUSE", "LEGACY_LTHOUSEN",
        "LEGACY_LTHOUSESCENE", "LEGACY_LTIDS", "LEGACY_LTKIND", "LEGACY_LTLOOK", "LEGACY_LTMENU", "LEGACY_LTMOTION", "LEGACY_LTMOUNT",
        "LEGACY_LTMOUNTA", "LEGACY_LTMOUNTMODE", "LEGACY_LTNAME", "LEGACY_LTPADROSTER", "LEGACY_LTPANELDATA", "LEGACY_LTPANELREPLY",
        "LEGACY_LTPANELSWEEP", "LEGACY_LTPOKE", "LEGACY_LTPOKEOFFS", "LEGACY_LTPOKEVAL", "LEGACY_LTPOKEVALS", "LEGACY_LTREPOS", "LEGACY_LTRIDING",
        "LEGACY_LTROSTER", "LEGACY_LTSTATS", "LEGACY_LTSWALLOW", "LEGACY_LTSWEEP", "LEGACY_LTTASK", "LEGACY_LTTASKSWEEP", "LEGACY_LTVAR",
        "LEGACY_LTZONE", "LEGACY_LTZONEBLOB",
        "LEGACY_FAREWELLCONFIRM", "LEGACY_FAREWELLSCRIPT", "LEGACY_SCRIPTARG",
        "LEGACY_TRACEPOS",
    ];

    /// <summary>The town's storage only; the Battle process opens no storage and never reads it.</summary>
    public static IReadOnlyList<string> Storage { get; } = ["LEGACY_POSTGRES"];

    /// <summary>Every list together.</summary>
    public static IEnumerable<string> All => Battle.Concat(GameOnly).Concat(Storage);

    /// <summary>The Battle list's values in this process, sorted by name (a missing variable is empty).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> BattleValues() =>
        [.. Battle.Order(StringComparer.Ordinal)
            .Select(name => new KeyValuePair<string, string>(name, Environment.GetEnvironmentVariable(name) ?? ""))];
}
