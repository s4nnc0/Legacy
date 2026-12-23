using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

/// <summary>The element added to a participant's weapon copy (Add Element).</summary>
public readonly record struct WeaponImbue(byte Type, byte Level, byte Bars)
{
    public const int TypeOffset = 54, LevelOffset = 55, BarsOffset = 56, PackedOffset = 290;

    public static WeaponImbue None => default;

    /// <summary>Wire 290: type in the high nibble, level in the low one.</summary>
    public byte Packed => (byte)((Type << 4) | Level);

    /// <summary>
    /// The element of the loadout's copy: the one the launch froze into the loadout, else the copy's own; none for a loan, a copy not
    /// found, or a copy without element.
    /// </summary>
    public static WeaponImbue Of(ParticipantLoadout? loadout)
    {
        if (loadout is null || loadout.IsLoan)
            return None;
        if (loadout.WeaponElement is { } frozen)
            return frozen;
        var character = loadout.Character;
        var instanceId = loadout.WeaponInstanceId != 0 ? loadout.WeaponInstanceId : character.EquippedWeaponInstanceId;
        if (instanceId == 0)
            return None;
        WeaponInstance? copy = null;
        foreach (var item in character.Weapons)
            if (item.Id == instanceId && item.CatalogId == loadout.Weapon.CatalogId)
            {
                copy = item;
                break;
            }
        if (copy is not { ElementType: >= 1 and <= WeaponInstance.MaximumElementType, ElementLevel: >= 1 and <= WeaponInstance.MaximumElementLevel })
            return None;
        return new WeaponImbue(copy.ElementType, copy.ElementLevel,
            Math.Min(copy.ElementalSpecialUpgradeBars, WeaponInstance.MaximumElementalSpecialUpgradeBars));
    }

    /// <summary>Wire 54..56 and 290 of a participant record.</summary>
    public void WriteWire(Span<byte> record)
    {
        if (record.Length <= PackedOffset)
            throw new ArgumentException("A participant record holds wire 0..392.", nameof(record));
        record[TypeOffset] = Type;
        record[LevelOffset] = Level;
        record[BarsOffset] = Bars;
        record[PackedOffset] = Packed;
    }
}
