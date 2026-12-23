namespace Legacy.Server.Battle;

/// <summary>
/// What a special item gives a participant at the start of a battle, as the client applies it to itself in the bootstrap.
/// </summary>
public static class BattleStartItems
{
    private static readonly (ushort Item, int Flasks)[] FlaskItems = [(744, 1), (745, 2), (52, 3), (746, 4), (53, 5), (747, 6)];

    public const ushort Ginseng = 75;
    public const ushort AgedWine = 47;

    public static (int Flasks, bool ComboOne, bool FullMusou) Of(ushort item)
    {
        var flasks = 0;
        foreach (var (id, count) in FlaskItems)
            if (BattleItemElements.Has(item, id))
                flasks = count;
        return (flasks, BattleItemElements.Has(item, Ginseng), BattleItemElements.Has(item, AgedWine));
    }
}
