namespace Legacy.Server.Battle;

/// <summary>The capture meter of a melee base.</summary>
public static class BaseCaptureMeter
{
    public const int Arrows = 8;

    private static readonly int[] KeyUnits = [0, 4, 8, 4, 1, 2, 4];

    public static int KeyUnitsOf(int type) => type is >= 0 and < 7 ? KeyUnits[type] : 0;

    /// <summary>The meter once <paramref name="down"/> key units of a base of this type have fallen.</summary>
    public static byte AfterKeyUnits(int type, int down) =>
        KeyUnitsOf(type) is > 0 and var units ? (byte)Math.Clamp(down * Arrows / units, 0, Arrows) : (byte)0;

    public static byte AfterTroops(int knockouts, int quota) =>
        quota > 0 ? (byte)Math.Clamp(knockouts * Arrows / quota, 0, Arrows) : (byte)0;
}
