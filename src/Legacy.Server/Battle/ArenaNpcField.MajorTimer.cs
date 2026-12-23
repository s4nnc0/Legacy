using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    public const string MajorTimerWords = "40 s from the major, no hold after it";

    public const string MajorBlocksWords = "40 s from the major, no hold of its survivors after it";

    public const string MajorStandingWords = " (the engagement hold, troopSurvivors keep, survivorHold near and the grace after the last fight " +
        "hold only a troops-base squad: the members that still stand leave with the return, event 33, and the whole group of five comes back)";

    /// <summary>
    /// Under timer / blocks: a field soldier formation whose return no hold of its survivors delays after its major's 40 s.
    /// </summary>
    private bool MajorTimed(Group group) => RespawnTimed && group.Source.Base < 0 && group.Source.Role == CampaignUnitRole.Soldier;

    internal static bool CampaignMajorTimed => _troopRespawnRule != TroopRespawnTestingRule.Off;

    /// <summary>Under timer / blocks.</summary>
    internal static bool CampaignMajorDue(int squadBase, CampaignUnitRole role, TimeSpan majorDownAt, TimeSpan now) =>
        _troopRespawnRule != TroopRespawnTestingRule.Off && squadBase < 0 && role == CampaignUnitRole.Soldier && now >= majorDownAt + RespawnTimer;

    /// <summary>How long after its fall a member's record may still lie on the client that frees it itself.</summary>
    internal static TimeSpan MajorCorpseHold => ArenaMatch.DropHoldLimit;

    /// <summary>Under timer / blocks.</summary>
    internal bool MajorTimedObject(ushort objectId)
    {
        if (!RespawnTimed)
            return false;
        foreach (var group in _groups)
            if (group.Source.ObjectId == objectId)
                return MajorTimed(group);
        return false;
    }

    /// <summary>Under timer / blocks: a member of a Campaign soldier formation of the field fell.</summary>
    internal static bool CampaignMajorFell(int squadBase, CampaignUnitRole role) =>
        _troopRespawnRule != TroopRespawnTestingRule.Off && squadBase < 0 && role == CampaignUnitRole.Soldier;

    internal static bool CampaignCorpseLies(TimeSpan fellAt, TimeSpan now) => now - fellAt < MajorCorpseHold;

    public static Func<string, string>? MajorLineEdit(TroopRespawnTestingRule rule, Func<string, string>? inner)
    {
        if (rule == TroopRespawnTestingRule.Off)
            return inner;
        var words = (rule == TroopRespawnTestingRule.Blocks ? MajorBlocksWords : MajorTimerWords) + MajorStandingWords;
        string Edit(string line) => line
            .Replace("Campaign), with the holds of its survivors", "Campaign), " + words, StringComparison.Ordinal)
            .Replace("; a Campaign formation waits for a member within", "; a Campaign troops base's squad waits for a member within", StringComparison.Ordinal);
        return inner is null ? Edit : line => Edit(inner(line));
    }
}
