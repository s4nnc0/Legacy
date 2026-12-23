using System.Collections.Concurrent;

namespace Legacy.Server.Game;

/// <summary>What the battles fought so far did to a Campaign's fronts.</summary>
public static class CampaignFrontProgress
{
    public const int DefeatedTroops = 1000;
    public const int VictorTroops = 500;
    public const uint MoraleStep = 100;
    public const uint MaximumMorale = 2000;

    private static readonly ConcurrentDictionary<(uint Campaign, int Front), (int First, int Second)> Losses = new();
    private static readonly ConcurrentDictionary<uint, (int First, int Second)> Morale = new();

    /// <summary>One finished battle: <paramref name="side"/> is the player's side (0 or 1), the winner when it won.</summary>
    public static void Record(uint campaign, int front, int side, bool victory, bool defeat, int knockouts)
    {
        if (front is < 0 or >= CampaignCouncil.FrontCount || side is < 0 or > 1 || (!victory && !defeat))
            return;
        var winner = victory ? side : 1 - side;
        var first = winner == 0 ? VictorTroops : DefeatedTroops + knockouts;
        var second = winner == 1 ? VictorTroops : DefeatedTroops + knockouts;
        Losses.AddOrUpdate((campaign, front), (first, second),
            (_, current) => (current.First + first, current.Second + second));
        var step = winner == 0 ? (1, -1) : (-1, 1);
        Morale.AddOrUpdate(campaign, step, (_, current) => (current.First + step.Item1, current.Second + step.Item2));
    }

    /// <summary>The front as the council should show it now.</summary>
    public static CampaignFront Apply(uint campaign, int front, CampaignFront value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!Losses.TryGetValue((campaign, front), out var losses))
            return value;
        return value with
        {
            FirstTroops = Reduce(value.FirstTroops, losses.First),
            SecondTroops = Reduce(value.SecondTroops, losses.Second),
        };
    }

    /// <summary>The morale of both sides as the council should show it now.</summary>
    public static (uint First, uint Second) ApplyMorale(uint campaign, uint first, uint second)
    {
        if (!Morale.TryGetValue(campaign, out var steps))
            return (first, second);
        return (Step(first, steps.First), Step(second, steps.Second));
    }

    public static void Clear()
    {
        Losses.Clear();
        Morale.Clear();
    }

    private static uint Step(uint morale, int steps)
    {
        var value = (long)morale + steps * (long)MoraleStep;
        return (uint)Math.Clamp(value, 0, MaximumMorale);
    }

    /// <summary>The loss falls on the leading general of the side first, as the panel lists them in order.</summary>
    private static IReadOnlyList<ushort> Reduce(IReadOnlyList<ushort> troops, int loss)
    {
        var remaining = loss;
        var result = new ushort[troops.Count];
        for (var index = 0; index < troops.Count; index++)
        {
            var taken = Math.Min(remaining, troops[index]);
            result[index] = (ushort)(troops[index] - taken);
            remaining -= taken;
        }
        return result;
    }
}
