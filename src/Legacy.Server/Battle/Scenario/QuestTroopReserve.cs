namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The reserve of a quest battle's Troops base (type 2) that event 8 sets before each event 15 of a squad of its garrison, one rule for the
/// city quests and the Courtyard's TNG quests.
/// </summary>
internal static class QuestTroopReserve
{
    /// <summary>The largest value event 8 carries.</summary>
    internal const int Maximum = 100;

    internal static byte Of(int counted, int standing, int bodies)
    {
        if (bodies is < 1 or > Maximum)
            throw new ArgumentOutOfRangeException(nameof(bodies), "A group of 1..100 bodies.");
        return (byte)Math.Clamp(CampaignBattleRuntime.TroopQuota - counted - standing, bodies, Maximum);
    }
}
