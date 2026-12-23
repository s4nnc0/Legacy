namespace Legacy.Server.Persistence.Gateway;

/// <summary>The end of a Campaign battle that also gives a Spirit.</summary>
public sealed partial class PersistenceGateway
{
    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit)
    {
        if (_journal is not null)
            return RecordCampaignKeyed(new CampaignBattleEntry(accountId, characterId, battleKey, victory, defeat, knockouts,
                basesCaptured, officersDefeated, flaskUpgrades, honor, elapsed, CampaignProcess) { Spirit = spirit });
        try
        {
            return AfterBattle(() => _campaign.RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts,
                basesCaptured, officersDefeated, flaskUpgrades, honor, elapsed, spirit));
        }
        finally
        {
            Drop(characterId);
        }
    }
}
