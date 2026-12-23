namespace Legacy.Server.Battle;

/// <summary>What the server's own item rules give (<see cref="Configuration.ServerItemTestingRule"/>).</summary>
public static class BattleSupportItems
{
    public const ushort BuddhistScriptures = 38, ConfucianClassics = 39, HuaTuosJournal = 44, Elixir = 45, HerbalElixir = 46;

    /// <summary>The Life a named enemy felled gives the Journal's holder.</summary>
    public const int HuaTuoLife = 50;

    /// <summary>The Honor with a support item, as the client's Battle Report computes it.</summary>
    public static int Honor(int baseHonor, ushort support) =>
        support == 0 ? baseHonor
        : BattleItemElements.Has(support, BuddhistScriptures) ? baseHonor * 15 / 10
        : BattleItemElements.Has(support, ConfucianClassics) ? baseHonor * 20 / 10
        : baseHonor;

    public static string? FactorText(ushort support) =>
        support == 0 ? null
        : BattleItemElements.Has(support, BuddhistScriptures) ? "1.5"
        : BattleItemElements.Has(support, ConfucianClassics) ? "2"
        : null;

    /// <summary>The Life an Elixir gives every <see cref="ElixirInterval"/>.</summary>
    public static int ElixirLife(ushort item, int lifeLevel) =>
        item == 0 ? 0
        : BattleItemElements.Has(item, HerbalElixir) ? lifeLevel / 2 + 2
        : BattleItemElements.Has(item, Elixir) ? lifeLevel / 2 + 1
        : 0;

    public static readonly TimeSpan ElixirInterval = TimeSpan.FromSeconds(2);

    /// <summary>Whether <paramref name="item"/> is or carries Hua Tuo's Journal (44; e.g. 224 = 44 + 47).</summary>
    public static bool CarriesJournal(ushort item) => item != 0 && BattleItemElements.Has(item, HuaTuosJournal);
}
