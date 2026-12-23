namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    /// <summary>
    /// The Musou motions of the general a Spirit shows the participant as, which <see cref="ObserveAction"/> reads instead of the weapon's;
    /// null: the weapon's.
    /// </summary>
    public bool[]? SpiritMotions { get; set; }
}

public sealed partial class BattleMusouCatalog
{
    /// <summary>
    /// The action set of weapon row <paramref name="weapon"/> as the row holds it and that set's Musou motions; null without the tables, or
    /// for a row or a set they do not hold.
    /// </summary>
    internal static (int Set, bool[] Musou)? RowSetOf(ushort weapon)
    {
        if (_current is not { } catalog || weapon >= catalog._weapons.Length / WeaponStride)
            return null;
        var set = (int)catalog._weapons[weapon * WeaponStride + 18];
        return set < ActionSets ? (set, catalog._motions[set]) : null;
    }
}
