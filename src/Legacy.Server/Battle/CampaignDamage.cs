using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// testing.campaignDamage: the hits of a Campaign battle outside testing.progression retail (which has its own path, items and rewards and
/// keeps them).
/// </summary>
public static class CampaignDamage
{
    public static CampaignDamageTestingRule Rule { get; private set; }

    /// <summary>The hooks of the Campaign battle act: retail, and testing.progression is not retail.</summary>
    public static bool On => Rule == CampaignDamageTestingRule.Retail && !ProgressionRules.Retail;

    /// <summary>The client's tables of a hit are loaded: the NPC stat rows, the weapon rows and the powers of the moves.</summary>
    public static bool Ready => NpcStatTable.Loaded && BattleWeaponStats.Loaded && BattleMusouPower.Loaded;

    public static void Use(CampaignDamageTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.campaignDamage must be flat or retail.");
        Rule = rule;
    }

    internal const string FlatBodies = "field officers (prototypes 18-22, 30-34, 42-49), base officers (26, 38, 50), supply officers (28, 29, 40, 41), " +
        "the generals of testing.spirits (2, 3) and Juggernauts (228) stay 400 / 120, every hit between NPCs 60 and a move of the player " +
        "whose power is not known 400";

    /// <summary>The start line of testing.campaignDamage.</summary>
    public static string StartLine() =>
        $"Campaign damage: {Rule} (" + (Rule != CampaignDamageTestingRule.Retail
            ? "a hit of the player 400, a hit of an NPC 120, whatever the weapon and the troop"
            : ProgressionRules.Retail ? "no effect beside progression retail, whose Campaign battles have their own hits"
            : !Ready ? $"no effect: {Missing()}; every hit 400 / 120 unchanged"
            : "the player's hit on a troop, a base commander or a base captain and theirs on the player by the weapon's and the troop's " +
              "Attack and Defense and the move's power; the Life bars and the meat bun's 50 in the client's own scale; " + FlatBodies) + ").";

    /// <summary>The start line, as one warning when a missing table leaves retail without effect.</summary>
    internal static void Announce()
    {
        if (On && !Ready)
            ConsoleLog.Warning(StartLine());
        else
            ConsoleLog.Info(StartLine());
    }

    private static string Missing() =>
        !NpcStatTable.Loaded ? NpcStatTable.Describe()
        : !BattleWeaponStats.Loaded ? "the weapon rows (LoadData/4002/00000002.bin) are not loaded"
        : "the powers of the moves (LoadData/0006/ct000000.bin) are not loaded";
}
