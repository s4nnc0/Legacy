namespace Legacy.Server.Persistence;

public interface IOutdoorIntroductionRepository
{
    bool IsRulerGreetingCompleted(int accountId, int characterId);
    bool TryCompleteRulerGreetingAndGrantWeapon(int accountId, int characterId, DateTimeOffset characterCreatedAt);
}
