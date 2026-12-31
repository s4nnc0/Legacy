using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Login;

public static class CreationValidation
{
    /// <summary>The first and last origin of the creation grid.</summary>
    public const short FirstOrigin = 1, LastOrigin = 59;

    public const byte LastBody = 3;

    public const int FaceBases = 8;

    public const int MaleFaceDetails = 9;

    public const int FemaleFaceDetails = 7;

    public const ushort FirstHairstyle = 1, LastHairstyle = 10;

    public const byte FirstMalePersonality = 80, LastMalePersonality = 114, FirstFemalePersonality = 115, LastFemalePersonality = 139;

    public const ushort LastColour = 0x50FF;

    public const int BodyRefused = -40412, FaceRefused = -40413, HairstyleRefused = -40414, PersonalityRefused = -40415, SkinRefused = -40416,
        HairColourRefused = -40417, EyeRefused = -40418, LastByteRefused = -40419, ForceRefused = -40421;

    private static readonly FaultLineBudget Budget = new(1, TimeSpan.FromSeconds(1));

    private static volatile CreationValidationTestingRule _rule = CreationValidationTestingRule.Off;

    /// <summary>The rule of every request and packet afterwards (testing.creationValidation, set once at start in both roles).</summary>
    public static CreationValidationTestingRule Rule => _rule;

    /// <summary>The rule's own switch.</summary>
    public static bool On => _rule != CreationValidationTestingRule.Off;

    /// <summary>The hooks' test: false under off.</summary>
    public static bool Active => On;

    /// <summary>The warning lines of the refusals.</summary>
    internal static FaultLineBudget Lines => Budget;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CreationValidationTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.creationValidation must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>What 03:01 refuses a record with before the storage is asked, or 0.</summary>
    public static int Refusal(LoginSessionContext session, CharacterAppearance appearance, byte lastByte, bool sameName)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(appearance);
        var code = Active || sameName ? OriginRefusal(appearance.Origin, out var reason) : NoRefusal(out reason);
        if (code == 0 && CharacterNames.Refusal(session, appearance.Name) is var name and not 0)
            return name;
        if (code == 0 && Active)
            code = LookRefusal(appearance, lastByte, out reason);
        if (code != 0 && Budget.Admit($"Login[{session.ConnectionId}] character creation refused (Account: {session.AccountId}): {reason}; the client's " +
                                      $"creation check sends no such record; answered {code}, nothing stored.") is { } line)
            ConsoleLog.Warning(line);
        return code;
    }

    internal static int OriginRefusal(short origin, out string reason)
    {
        if (origin is < FirstOrigin or > LastOrigin)
        {
            reason = $"origin {origin} is outside {FirstOrigin}..{LastOrigin}";
            return SameName.OriginRefused;
        }
        return NoRefusal(out reason);
    }

    internal static int LookRefusal(CharacterAppearance appearance, byte lastByte, out string reason)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var gender = appearance.Gender;
        var (face, hairstyle) = unchecked(((ushort)appearance.Face, (ushort)appearance.Hairstyle));
        var (skin, hair, eye) = unchecked(((ushort)appearance.SkinColor, (ushort)appearance.HairColor, (ushort)appearance.EyeColor));
        var (code, why) =
            appearance.BodyType > LastBody ? (BodyRefused, $"body {appearance.BodyType} is outside 0..{LastBody}") :
            !FaceOffered(gender, face) ? (FaceRefused,
                $"face {face} is no base 1..701 with a detail 0..{(gender == 0 ? MaleFaceDetails : FemaleFaceDetails) - 1}") :
            hairstyle is < FirstHairstyle or > LastHairstyle ? (HairstyleRefused, $"hairstyle {hairstyle} is outside {FirstHairstyle}..{LastHairstyle}") :
            !PersonalityOffered(gender, appearance.Personality) ? (PersonalityRefused, $"personality {appearance.Personality} is outside " +
                (gender == 0 ? $"{FirstMalePersonality}..{LastMalePersonality}" : $"{FirstFemalePersonality}..{LastFemalePersonality}")) :
            skin > LastColour ? (SkinRefused, $"the skin colour 0x{skin:X4} is above 0x{LastColour:X4}") :
            hair > LastColour ? (HairColourRefused, $"the hair colour 0x{hair:X4} is above 0x{LastColour:X4}") :
            eye > LastColour ? (EyeRefused, $"the eye colour 0x{eye:X4} is above 0x{LastColour:X4}") :
            lastByte != 0 ? (LastByteRefused, $"the last byte {lastByte} is not 0") :
            ForceLabels.Active && !ForceLabels.Creatable(appearance.Force) ? (ForceRefused, $"force {appearance.Force} is none of the open world's") :
            (0, "");
        reason = why;
        return code;
    }

    private static int NoRefusal(out string reason)
    {
        reason = "";
        return 0;
    }

    public static bool FaceOffered(byte gender, ushort face)
    {
        if (gender > 1 || face < 1)
            return false;
        var basis = (face - 1) / 100;
        var detail = (face - 1) % 100;
        return basis < FaceBases && detail < (gender == 0 ? MaleFaceDetails : FemaleFaceDetails);
    }

    public static bool PersonalityOffered(byte gender, byte personality) => gender switch
    {
        0 => personality is >= FirstMalePersonality and <= LastMalePersonality,
        1 => personality is >= FirstFemalePersonality and <= LastFemalePersonality,
        _ => false,
    };

    /// <summary>The start line of testing.creationValidation.</summary>
    public static string StartLine() => $"Creation validation: {_rule} (" + (Active
        ? "the client's own lists per gender, refusals -40410..-40421; a stored look or origin outside the client's tables is sent " +
          "with a safe value, the stored row unchanged)."
        : "a creation record is stored as it comes, only a gender above 1 is refused; a stored look and origin are sent as they are).");
}
