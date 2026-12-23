using Legacy.Server.Domain;

namespace Legacy.Server.Battle.Split;

/// <summary>The frozen bytes of a battle copy on the link (<see cref="WeaponBattleCopy"/>).</summary>
public static class LinkBattleCopy
{
    public const int ElementLength = 3;

    /// <summary>An emblem on the link: null for 0 (Thrust), else the value.</summary>
    public static byte? ToLink(byte emblem) => emblem == 0 ? null : emblem;

    /// <summary>The element on the link: type, level, bars; null for none.</summary>
    public static byte[]? ToLink(WeaponImbue? element) => element is { } value ? [value.Type, value.Level, value.Bars] : null;

    /// <summary>Emblem 1 from the link (absent = 0); <see cref="InvalidDataException"/> above 3.</summary>
    public static byte Emblem1Of(byte? link) => link is not { } value ? (byte)0
        : value <= WeaponEmblems.MaximumEmblem1 ? value : throw new InvalidDataException($"Emblem 1 {value} is not 0..{WeaponEmblems.MaximumEmblem1}.");

    /// <summary>Emblem 6 from the link (absent = 0); <see cref="InvalidDataException"/> above 5.</summary>
    public static byte Emblem6Of(byte? link) => link is not { } value ? (byte)0
        : value <= WeaponEmblems.MaximumEmblem6 ? value : throw new InvalidDataException($"Emblem 6 {value} is not 0..{WeaponEmblems.MaximumEmblem6}.");

    /// <summary>
    /// The element from the link (absent = none); <see cref="InvalidDataException"/> for another length or a value out of range.
    /// </summary>
    public static WeaponImbue? ElementOf(byte[]? link) => link is null ? null
        : IsElement(link) ? new WeaponImbue(link[0], link[1], link[2])
        : throw new InvalidDataException($"The weapon element holds {ElementLength} bytes: type 1..{WeaponInstance.MaximumElementType}, " +
            $"level 1..{WeaponInstance.MaximumElementLevel}, bars 0..{WeaponInstance.MaximumElementalSpecialUpgradeBars}.");

    private static bool IsElement(byte[] link) => link is [>= 1 and <= WeaponInstance.MaximumElementType,
        >= 1 and <= WeaponInstance.MaximumElementLevel, <= WeaponInstance.MaximumElementalSpecialUpgradeBars];

    /// <summary>The refusal of a CreateMatch whose loadout carries a value no copy has; null when absent or in range.</summary>
    public static string? Refusal(LinkLoadout loadout, string name)
    {
        ArgumentNullException.ThrowIfNull(loadout);
        if (loadout.Emblem1 is > WeaponEmblems.MaximumEmblem1)
            return $"{name}.Loadout.Emblem1: {loadout.Emblem1} (0..{WeaponEmblems.MaximumEmblem1})";
        if (loadout.Emblem6 is > WeaponEmblems.MaximumEmblem6)
            return $"{name}.Loadout.Emblem6: {loadout.Emblem6} (0..{WeaponEmblems.MaximumEmblem6})";
        if (loadout.WeaponElement is { } element && !IsElement(element))
            return $"{name}.Loadout.WeaponElement: " + (element.Length == ElementLength ? Convert.ToHexString(element) : $"{element.Length} bytes") +
                $" ({ElementLength} bytes: type 1..{WeaponInstance.MaximumElementType}, level 1..{WeaponInstance.MaximumElementLevel}, " +
                $"bars 0..{WeaponInstance.MaximumElementalSpecialUpgradeBars})";
        return null;
    }
}
