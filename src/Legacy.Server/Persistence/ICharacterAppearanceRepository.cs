using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The fields a Beauty Treatment changes; the name, origin and gender stay.</summary>
public sealed record AppearanceChange(byte BodyType, short Face, short Hairstyle, byte Personality, short SkinColor,
    short HairColor, short EyeColor);

public enum AppearanceChangeOutcome
{
    Changed,
    UnknownCharacter,
    InsufficientLegacyPoints,
}

public sealed record AppearanceChangeResult(AppearanceChangeOutcome Outcome, Character? Character, CharacterEconomy? Economy);

public interface ICharacterAppearanceRepository
{
    /// <summary>Stores the new appearance and pays its Legacy Points in one save, or changes nothing.</summary>
    AppearanceChangeResult ChangeAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        AppearanceChange change, long legacyPointCost, bool saveForMakeUp);

    /// <summary>The appearance saved by a Beauty Treatment for Make-up, or null.</summary>
    AppearanceChange? GetSavedAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt);
}
