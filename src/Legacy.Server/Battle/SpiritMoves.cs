using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// A Spirit or Soul special item that makes its carrier a musou general, as the client decides and shows it; the reads of
/// <see cref="SpiritsTestingRule.Moves"/>.
/// </summary>
public static class SpiritMoves
{
    /// <summary>The type of a Spirit's or Soul's Advanced Upgrade position.</summary>
    public const byte SpiritAdvanceType = FlaskRingMirror.ItemAdvance;

    public const byte NoItemType = 9;

    /// <summary>The battle modes whose model choice does not read the item: 0x11 and 0x15.</summary>
    public const byte ShowdownMode = 0x11, NoItemMode = 0x15;

    /// <summary>Battle mode 1, whose maps 20, 3 and 13 set the melee type themselves.</summary>
    public const byte MeleeMode = 1;

    /// <summary>The weapon of general g: 431 + g.</summary>
    public const int GeneralWeaponBase = 431;

    /// <summary>The generals the named items give: 2 (Zhao Yun)..</summary>
    public const int FirstGeneral = 2, LastGeneral = 51;

    /// <summary>The general g of a Spirit or Soul, or −1 for any other item.</summary>
    public static int GeneralOf(ushort item) => item switch
    {
        >= 77 and <= 124 => item - 0x4B,
        >= 474 and <= 521 => item - 0x1A8,
        >= 125 and <= 172 => item - 0x7B,
        >= 522 and <= 569 => item - 0x1D8,
        _ => -1,
    };

    /// <summary>
    /// The weapon of the item's general (431 + g) for the 50 generals the named items give (77..172, 474, 475, 522, 523).
    /// </summary>
    public static ushort? GeneralWeaponOf(ushort item) =>
        GeneralOf(item) is >= FirstGeneral and <= LastGeneral and var general ? (ushort)(GeneralWeaponBase + general) : null;

    /// <summary>
    /// The action set of the item's general (its weapon's row byte 18), or −1 when the item names none or the tables lack it.
    /// </summary>
    public static int GeneralSetOf(ushort item) =>
        GeneralWeaponOf(item) is { } weapon && BattleMusouCatalog.RowSetOf(weapon) is { } row ? row.Set : -1;

    internal static bool[]? GeneralMusouMotionsOf(ushort item) =>
        GeneralWeaponOf(item) is { } weapon && BattleMusouCatalog.RowSetOf(weapon) is { } row ? row.Musou : null;

    public static byte MeleeTypeOf(byte mode, byte map, byte wire) =>
        mode != MeleeMode ? wire : map == 20 ? NoItemType : map is 3 or 13 ? (byte)7 : wire;

    /// <summary>The client shows the participant as its general.</summary>
    public static bool Transforms(bool running, byte advanceType, ushort item, uint configurationFlags, byte mode, byte map,
        byte meleeWire, byte campaignType) =>
        running && advanceType == SpiritAdvanceType && BattleItemElements.IsSpiritOrSoul(item) &&
        (configurationFlags & FlaskRingMirror.SpecialItemsOff) == 0 && mode is not (ShowdownMode or NoItemMode) &&
        MeleeTypeOf(mode, map, meleeWire) != NoItemType && campaignType != NoItemType;
}
