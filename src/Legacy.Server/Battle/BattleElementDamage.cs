namespace Legacy.Server.Battle;

/// <summary>The element's share of a hit, a server rule (the client computes no damage).</summary>
public static class BattleElementDamage
{
    public const int PhoenixWithoutElementPermille = 250;

    /// <summary>The element base in thousandths (0 for Normal, Vorpal and none).</summary>
    public static int BasePermille(int element) => element switch
    {
        1 => 175,
        2 => 250,
        4 => 500,
        5 => 500,
        _ => 0,
    };

    /// <summary>The damage with the element's share added: ⌊damage × (1000 + permille) / 1000⌋.</summary>
    public static int Apply(int damage, int permille) =>
        permille <= 0 || damage <= 0 ? damage : (int)Math.Min(int.MaxValue, (long)damage * (1000 + permille) / 1000);
}
