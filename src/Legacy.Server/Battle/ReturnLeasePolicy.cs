using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>Which live Game return lease a new Results lease may replace (<see cref="ReturnLeaseTestingRule"/>).</summary>
public static class ReturnLeasePolicy
{
    private static ReturnLeaseTestingRule _rule = ReturnLeaseTestingRule.Strict;

    public static ReturnLeaseTestingRule Rule => _rule;

    public static void Use(ReturnLeaseTestingRule rule) => _rule = rule;

    /// <summary>
    /// True when the Results lease of <paramref name="battle"/> takes the place of the live lease instead of being refused.
    /// </summary>
    public static bool MayReplace(GameReturnAdmission existing, BattleAdmission battle)
    {
        if (_rule == ReturnLeaseTestingRule.Strict || existing.Result is not null ||
            existing.AccountId != battle.AccountId || existing.CharacterId != battle.CharacterId)
            return false;
        if (existing.Destination == GameReturnDestination.House)
            return true;
        return _rule == ReturnLeaseTestingRule.NewestWins && existing.Destination == GameReturnDestination.Results &&
               (existing.SourceConnectionId < battle.SourceConnectionId ||
                existing.SourceConnectionId == battle.SourceConnectionId && existing.Generation < battle.Generation);
    }
}
