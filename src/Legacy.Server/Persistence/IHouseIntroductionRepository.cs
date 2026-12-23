namespace Legacy.Server.Persistence;

public interface IHouseIntroductionRepository
{
    bool IsHouseIntroductionCompleted(int accountId, int characterId);
    bool TryCompleteHouseIntroduction(int accountId, int characterId, DateTimeOffset characterCreatedAt);
}
