using System.Collections.Concurrent;
using Legacy.Server.World;

namespace Legacy.Server.Battle;

/// <summary>The end of a Campaign battle as the Game side needs it for Results and the way back to the War Council.</summary>
public sealed record CampaignBattleResult(int AccountId, int CharacterId, uint Campaign, CampaignBattleOutcome Outcome,
    ushort KnockoutCount, TimeSpan Elapsed, int ReturnScene, SceneSpawn? ReturnSpawn)
{
    public bool IsVictory => Outcome is CampaignBattleOutcome.Victory or CampaignBattleOutcome.JudgedVictory;
    public bool IsDefeat => Outcome is CampaignBattleOutcome.Defeat or CampaignBattleOutcome.JudgedDefeat;

    /// <summary>Bases the player's K.O.s took (Results "Occupy").</summary>
    public int BasesCaptured { get; init; }

    /// <summary>Named officers the player defeated (Results "Commanders Defeated").</summary>
    public int OfficersDefeated { get; init; }

    /// <summary>Flask upgrades used (Results "Upgrades").</summary>
    public int FlaskUpgrades { get; init; }

    /// <summary>testing.spirits campaign: the Spirit the winner gets with the record; 0 for none (SpiritCampaign.cs).</summary>
    public ushort Spirit { get; init; }

    public int Honor => Math.Min(255, KnockoutCount / 10 + 10 * BasesCaptured + 5 * OfficersDefeated + 2 * FlaskUpgrades +
        (IsVictory ? 20 : IsDefeat ? 0 : 10));
}

/// <summary>
/// Campaign battle results handed from the Battle connection to the Game connection that the client opens for Results with the armed return
/// token (GameReturnRegistry).
/// </summary>
public static class CampaignBattleResults
{
    private static readonly ConcurrentDictionary<int, CampaignBattleResult> Pending = new();

    public static void Arm(CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Pending[result.CharacterId] = result;
    }

    public static bool TryTake(int accountId, int characterId, out CampaignBattleResult result)
    {
        if (Pending.TryRemove(characterId, out result!) && result.AccountId == accountId)
            return true;
        result = null!;
        return false;
    }
}
