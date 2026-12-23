using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class LoomScrollSupply
{
    /// <summary>The client's held count of a scroll: a u8, 255 the wall.</summary>
    public const byte Held = byte.MaxValue;

    private static volatile LoomScrollsTestingRule _rule = LoomScrollsTestingRule.Off;

    private static readonly Predicate<ItemStack> IsScroll = item => item is not null && LoomRules.Scrolls.Contains(item.ItemId);

    public static LoomScrollsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool Infinite => _rule == LoomScrollsTestingRule.Infinite;

    public static void Use(LoomScrollsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loomScrolls must be off or infinite; the configuration gives {rule:D}.");
        _rule = rule;
    }

    public static (ushort Item, int Held)[] Offered()
    {
        var offered = new (ushort Item, int Held)[LoomRules.Scrolls.Count];
        for (var index = 0; index < offered.Length; index++)
            offered[index] = (LoomRules.Scrolls[index], Held);
        return offered;
    }

    /// <summary>Leaves the element scrolls out of an attempt's items; the Ore and every other item stay.</summary>
    public static void LeaveOut(List<ItemStack> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        items.RemoveAll(IsScroll);
    }

    /// <summary>The start line of testing.loomScrolls.</summary>
    public static string StartLine(LoomScrollsTestingRule rule, LoomTestingRule loom) =>
        $"Loom scrolls: {rule} (" + (rule == LoomScrollsTestingRule.Infinite
            ? $"the House Loom's Add Element 288 offers {Held} of each element scroll: Thermal Scroll, Crystalline Scroll, Blitz " +
              "Scroll, Vorpal Ward and Wind Ward, the client's u8 wall; an attempt takes no scroll; the saved scrolls stay as they are" +
              (loom == LoomTestingRule.Off ? "; no effect: testing.loom is off" : "")
            : "the saved scrolls") + ").";
}
