namespace Legacy.Server.Game;

/// <summary>
/// The id of a character in the friend list (040C rows, then 0408 / 040A / 040D / 0A09 name a row by it) and of a party member:
/// <see cref="Base"/> plus the character id.
/// </summary>
public static class SocialId
{
    /// <summary>The first id: one above the highest body id of a scene.</summary>
    public const int Base = 0x00010000;

    /// <summary>The id of <paramref name="characterId"/> (a positive character id that fits).</summary>
    public static int Of(int characterId)
    {
        if (characterId <= 0 || characterId > int.MaxValue - Base)
            throw new ArgumentOutOfRangeException(nameof(characterId));
        return Base + characterId;
    }

    /// <summary>The character id an id names; false for an id below <see cref="Base"/> (0, the own body, a body).</summary>
    public static bool TryCharacter(int id, out int characterId)
    {
        characterId = id > Base ? id - Base : 0;
        return characterId > 0;
    }
}
