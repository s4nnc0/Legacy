namespace Legacy.Server.Persistence;

/// <summary>The Campaign battles of one character, as the War Records panel counts them.</summary>
public sealed record CampaignRecord(
    int AccountId,
    int CharacterId,
    DateTimeOffset CharacterCreatedAt,
    int Sorties,
    int Victories,
    int Defeats,
    int Knockouts,
    int BasesCaptured,
    int OfficersDefeated,
    int FlaskUpgrades,
    int Honor,
    int PlaySeconds,
    long LastBattleKey);

public interface ICampaignRecordRepository
{
    CampaignRecord? GetCampaignRecord(int accountId, int characterId);

    /// <summary>Adds one finished battle.</summary>
    bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed);

    /// <summary>
    /// The same battle with the Spirit its winner gets (testing.spirits campaign; 0: none), in the same save or transaction and under the
    /// same key.
    /// </summary>
    bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit) =>
        spirit == 0
            ? RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated,
                flaskUpgrades, honor, elapsed)
            : throw new NotSupportedException("This storage keeps no items with a Campaign record.");
}
