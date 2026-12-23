using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// <see cref="BaseElementsTestingRule.Each"/>: every ordinary base of a battle starts with an element drawn for it alone.
/// </summary>
public static partial class BattleBaseElements
{
    /// <summary>The launched bases with an element drawn for each base on its own.</summary>
    private static IReadOnlyList<CampaignMeleeBase> DrawEachElements(IReadOnlyList<CampaignMeleeBase> authored,
        IReadOnlyList<CampaignMeleeBase> launched)
    {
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
            var element = (byte)ElementRoll(ElementBound);
            drawn[index] = item with { Affinity = element };
            named.Add($"base {item.Index} side {item.Side} kind {item.Kind} = {NameOfElement(element)}");
        }
        if (named.Count == 0)
            return launched;
        ConsoleLog.Info("Base elements drawn for the battle (each): " + string.Join(", ", named) +
            "; supply and fake camps as launched.");
        return drawn;
    }

    /// <summary>The start line of <see cref="BaseElementsTestingRule.Each"/>.</summary>
    public static string EachElementsStartLine() =>
        "Base elements: Each (drawn for every battle out of 0 white, 1 Fire, 2 Ice, 3 Vorpal, 4 Wind and 5 Lightning: " +
        "every ordinary base its own, the two bases of a mirrored pair apart and a neutral base too; supply bases and fake " +
        "camps as launched).";
}
