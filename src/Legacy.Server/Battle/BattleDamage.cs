namespace Legacy.Server.Battle;

/// <summary>The damage of a player's hit on a player.</summary>
public static class BattleDamage
{
    public static double CorrectedAttack(int attack) => attack < 201 ? attack : 200 + (attack - 200) / 2.0;

    public static double CorrectedDefense(int defense) => defense < 200 ? defense + (200 - defense) / 10.0 : defense;

    public static int Physical(int attack, int defense, int power)
    {
        if (power <= 0)
            return 0;
        var damage = (int)Math.Floor(CorrectedAttack(attack) / CorrectedDefense(Math.Max(1, defense)) * power);
        return Math.Max(1, damage);
    }

    /// <summary>The Life correction: ×0.75 below half the maximum, ×0.5 below a quarter.</summary>
    public static int AfterLife(int damage, int life, int maximum)
    {
        if (damage <= 0 || maximum <= 0)
            return damage;
        var corrected = life * 4 < maximum ? damage / 2 : life * 2 < maximum ? damage * 3 / 4 : damage;
        return Math.Max(1, corrected);
    }
}
