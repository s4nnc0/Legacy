using Legacy.Server.Domain;
using Legacy.Server.Login;

namespace Legacy.Server.Game;

/// <summary>The look and the origin a packet carries for a stored character under testing.creationValidation retail.</summary>
public static class SafeLook
{
    public const int LastBody = 3, LastFaceBase = 13, LastHairstyle = 18, LastColour = 0x50FF;

    /// <summary>The last face detail the Beautician offers a male and a female (options 40013 and 41011).</summary>
    public const int LastMaleDetail = 13, LastFemaleDetail = 11;

    /// <summary>The personality the Beautician offers beside the creation screen's (options 10162 and 11172).</summary>
    public const byte OtherMalePersonality = 162, OtherFemalePersonality = 172;

    /// <summary>The first and last origin above 59 with a text (0x1804E0 + origin).</summary>
    public const int FirstUpperOrigin = 130, LastUpperOrigin = 140;

    /// <summary>The hooks' test: false under off.</summary>
    public static bool Active => CreationValidation.Active;

    /// <summary>The origin as stored when it is 0, 1..59 or 130..140, otherwise 0; always as stored under off.</summary>
    public static short Origin(short origin) => !Active || OriginShown(origin) ? origin : (short)0;

    /// <summary>
    /// <paramref name="character"/> itself when every field of its look and its origin has a table row (and always under off), otherwise a
    /// copy with the safe values.
    /// </summary>
    public static Character Of(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (!Active)
            return character;
        var gender = character.Gender > 1 ? (byte)0 : character.Gender;
        if (gender == character.Gender && OriginShown(character.Origin) && character.BodyType <= LastBody && FaceDrawn(gender, character.Face) &&
            HairstyleDrawn(character.Hairstyle) && PersonalityHeard(gender, character.Personality) && ColourDrawn(character.SkinColor) &&
            ColourDrawn(character.HairColor) && ColourDrawn(character.EyeColor))
            return character;
        return character with
        {
            Origin = Origin(character.Origin),
            Gender = gender,
            BodyType = character.BodyType <= LastBody ? character.BodyType : (byte)0,
            Face = FaceDrawn(gender, character.Face) ? character.Face : (short)1,
            Hairstyle = HairstyleDrawn(character.Hairstyle) ? character.Hairstyle : (short)1,
            Personality = PersonalityHeard(gender, character.Personality) ? character.Personality
                : gender == 0 ? CreationValidation.FirstMalePersonality : CreationValidation.FirstFemalePersonality,
            SkinColor = ColourDrawn(character.SkinColor) ? character.SkinColor : (short)0,
            HairColor = ColourDrawn(character.HairColor) ? character.HairColor : (short)0,
            EyeColor = ColourDrawn(character.EyeColor) ? character.EyeColor : (short)0,
        };
    }

    /// <summary>The fields <see cref="Of"/> replaces, by name and stored value; empty when there are none.</summary>
    internal static string Faults(Character character)
    {
        var safe = Of(character);
        if (ReferenceEquals(safe, character))
            return "";
        var faults = new List<string>();
        void Add(string name, int stored, int sent)
        {
            if (stored != sent)
                faults.Add($"{name} {stored}");
        }
        Add("origin", character.Origin, safe.Origin);
        Add("gender", character.Gender, safe.Gender);
        Add("body", character.BodyType, safe.BodyType);
        Add("face", character.Face, safe.Face);
        Add("hairstyle", character.Hairstyle, safe.Hairstyle);
        Add("personality", character.Personality, safe.Personality);
        Add("skin colour", character.SkinColor, safe.SkinColor);
        Add("hair colour", character.HairColor, safe.HairColor);
        Add("eye colour", character.EyeColor, safe.EyeColor);
        return string.Join(", ", faults);
    }

    /// <summary>Whether the Beautician takes the eleven codes of 033E 385 kind 1: always under off.</summary>
    public static bool Takes(byte gender, IReadOnlyList<int> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        if (!Active)
            return true;
        for (var feature = 1; feature <= 5; feature++)
            if (!CityBeauticianOptions.IsOffered(gender, codes[feature]))
                return false;
        return codes[6] <= LastColour && codes[7] <= LastColour && codes[8] <= LastColour;
    }

    private static bool OriginShown(short origin) =>
        (int)origin is 0 or >= CreationValidation.FirstOrigin and <= CreationValidation.LastOrigin or >= FirstUpperOrigin and <= LastUpperOrigin;

    private static bool FaceDrawn(byte gender, short face) =>
        face / 100 <= LastFaceBase && face % 100 >= 1 && face % 100 <= (gender == 0 ? LastMaleDetail : LastFemaleDetail);

    private static bool HairstyleDrawn(short hairstyle) => (int)hairstyle is >= 1 and <= LastHairstyle;

    private static bool PersonalityHeard(byte gender, byte personality) =>
        CreationValidation.PersonalityOffered(gender, personality) || personality == (gender == 0 ? OtherMalePersonality : OtherFemalePersonality);

    private static bool ColourDrawn(short colour) => unchecked((ushort)colour) <= LastColour;
}
