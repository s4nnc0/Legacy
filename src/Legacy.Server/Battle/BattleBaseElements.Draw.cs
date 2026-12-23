using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public static partial class BattleBaseElements
{
    private static BaseElementsTestingRule _elementsRule = BaseElementsTestingRule.White;

    /// <summary>The rule of every battle launched afterwards (set once at start).</summary>
    public static void UseElementsRule(BaseElementsTestingRule rule) => _elementsRule = rule;

    public static BaseElementsTestingRule ElementsRule => _elementsRule;

    /// <summary>Hook: a draw from 0 to the bound, exclusive.</summary>
    internal static Func<int, int> ElementRoll { get; set; } = bound => Random.Shared.Next(bound);

    /// <summary>The values a draw gives.</summary>
    internal const int ElementBound = 6;

    /// <summary>The launched bases with their elements for this battle.</summary>
    public static IReadOnlyList<CampaignMeleeBase> DrawElements(IReadOnlyList<CampaignMeleeBase> authored,
        IReadOnlyList<CampaignMeleeBase> launched)
    {
        ArgumentNullException.ThrowIfNull(authored);
        ArgumentNullException.ThrowIfNull(launched);
        if (_elementsRule == BaseElementsTestingRule.Each && authored.Count == launched.Count)
            return DrawEachElements(authored, launched);
        if (_elementsRule == BaseElementsTestingRule.White || authored.Count != launched.Count)
            return launched;
        var neutralWhite = _elementsRule == BaseElementsTestingRule.PairsNeutralWhite;
        var pairs = new Dictionary<int, byte>();
        var drawn = new CampaignMeleeBase[launched.Count];
        var named = new List<string>();
        for (var index = 0; index < launched.Count; index++)
        {
            var item = launched[index];
            if (!IsUnsetOrdinary(authored[index]))
            {
                drawn[index] = item;
                continue;
            }
            byte element;
            if (item.Side is 2 or 3)
            {
                if (!pairs.TryGetValue(item.Kind, out element))
                    pairs[item.Kind] = element = (byte)ElementRoll(ElementBound);
            }
            else
                element = neutralWhite ? None : (byte)ElementRoll(ElementBound);
            drawn[index] = item with { Affinity = element };
            named.Add($"base {item.Index} side {item.Side} kind {item.Kind} = {NameOfElement(element)}");
        }
        if (named.Count == 0)
            return launched;
        ConsoleLog.Info("Base elements drawn for the battle: " + string.Join(", ", named) + "; supply and fake camps as launched.");
        return drawn;
    }

    /// <summary>
    /// The bases <see cref="ForBattle"/> gives element 0: data value 6 (no flame on the client), type 1..6, neither a supply base nor a
    /// fake camp.
    /// </summary>
    private static bool IsUnsetOrdinary(CampaignMeleeBase item) =>
        item.Affinity == Unset && item.Type is >= 1 and <= 6 && !item.IsSupply && !item.IsFake;

    public static string NameOfElement(int element) => element switch
    {
        None => "none (white)",
        Fire => "Fire",
        Ice => "Ice",
        Vorpal => "Vorpal",
        Wind => "Wind",
        Lightning => "Lightning",
        _ => $"element {element}",
    };

    /// <summary>The start line of <see cref="BaseElementsTestingRule"/>.</summary>
    public static string ElementsStartLine(BaseElementsTestingRule rule) => $"Base elements: {rule} (" + rule switch
    {
        BaseElementsTestingRule.Pairs =>
            "drawn for every battle out of 0 white, 1 Fire, 2 Ice, 3 Vorpal, 4 Wind and 5 Lightning: one element per mirrored pair, " +
            "a neutral base its own; supply bases and fake camps as launched",
        BaseElementsTestingRule.PairsNeutralWhite =>
            "drawn for every battle out of 0 white, 1 Fire, 2 Ice, 3 Vorpal, 4 Wind and 5 Lightning: one element per mirrored pair, " +
            "a neutral base 0 (white); supply bases and fake camps as launched",
        _ => "every ordinary base starts with 0, a white flame, the same on every battle",
    } + ").";
}
