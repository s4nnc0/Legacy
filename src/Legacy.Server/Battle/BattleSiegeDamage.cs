namespace Legacy.Server.Battle;

/// <summary>What a hit takes from an inanimate object (an urn, an archer platform, a tower).</summary>
public static class BattleSiegeDamage
{
    public static int PerHit(int damage, int multiplierTenths) =>
        damage <= 0 || multiplierTenths <= 0 ? 1 : damage * multiplierTenths / 60 + 1;
}
