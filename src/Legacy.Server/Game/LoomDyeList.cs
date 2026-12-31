using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>testing.loomDyeList (<see cref="LoomDyeListTestingRule"/>): the order of the rows of the House Loom's Dye list.</summary>
public static class LoomDyeList
{
    private static volatile LoomDyeListTestingRule _rule = LoomDyeListTestingRule.FirstPage;

    public static LoomDyeListTestingRule Rule => _rule;

    /// <summary>The test of the hook: false under firstPage.</summary>
    public static bool DyeableFirst => _rule == LoomDyeListTestingRule.DyeableFirst;

    /// <summary>Sets testing.loomDyeList once at start; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(LoomDyeListTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loomDyeList must be firstPage or dyeableFirst; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.loomDyeList.</summary>
    public static string StartLine(LoomDyeListTestingRule rule, LoomTestingRule loom) =>
        $"Loom dye list: {rule} (" + (rule == LoomDyeListTestingRule.DyeableFirst
            ? "the Dye lists first the head, torso, arms and legs pieces it takes, not worn and not of a set colour (catalog byte 40), " +
              "in the Wardrobe's order over all its pages (gearClosetPages rotate; the fixed page or the stock rows otherwise), up to " +
              $"{LoomWireCodec.RowsPerGroup} a part, the worn piece after them, greyed, then the other pieces while there is room; Add " +
              "Element and the Wardrobe unchanged"
            : "the Dye lists Add Element's rows: the Wardrobe's first page") +
        (loom != LoomTestingRule.ElementDye ? "; no effect: testing.loom is not elementDye" : "") + ").";

    /// <summary>The rows of the five groups of the Dye's list under DyeableFirst.</summary>
    internal static ushort[][] RowsOf(Character character, ushort[][] listed, bool onlyListed = false)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(listed);
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var whole = !onlyListed && GearCloset.Rule != GearClosetTestingRule.Rows && GearCloset.PagesRule == GearClosetPagesTestingRule.Rotate;
        var rows = new ushort[LoomWireCodec.Groups][];
        for (var group = 0; group < rows.Length; group++)
        {
            var given = group < listed.Length && listed[group] is { } sent ? sent : Array.Empty<ushort>();
            if (group == LoomWireCodec.CapeGroup)
            {
                rows[group] = [];
                continue;
            }
            var piece = worn[group] != 0 && Array.IndexOf(given, worn[group]) >= 0 ? worn[group] : (ushort)0;
            IReadOnlyList<ushort> candidates = whole ? GearCloset.ListOf(character.Gender, (ClientGearCategory)group) : given;
            var room = LoomWireCodec.RowsPerGroup - (piece != 0 ? 1 : 0);
            var picked = new List<ushort>(LoomWireCodec.RowsPerGroup);
            for (var index = 0; index < candidates.Count && picked.Count < room; index++)
                if (candidates[index] != piece && LoomDyeRules.Dyeable(candidates[index]))
                    picked.Add(candidates[index]);
            if (piece != 0)
                picked.Add(piece);
            for (var index = 0; index < candidates.Count && picked.Count < LoomWireCodec.RowsPerGroup; index++)
                if (candidates[index] != piece && !LoomDyeRules.Dyeable(candidates[index]))
                    picked.Add(candidates[index]);
            rows[group] = [.. picked];
        }
        return rows;
    }
}
