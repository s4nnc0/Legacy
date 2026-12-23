using Legacy.Server.Configuration;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Small town service fixes (<see cref="TownFixesTestingRule"/>).</summary>
public static class TownFixes
{
    /// <summary>The Marshal's role and menu key.</summary>
    public const ushort MarshalRole = 7;

    private static volatile TownFixesTestingRule _rule = TownFixesTestingRule.None;

    public static TownFixesTestingRule Rule => _rule;

    public static void Use(TownFixesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.townFixes {rule} is not a rule.");
        _rule = rule;
    }

    /// <summary>
    /// Under MarshalQuest, true for the Quest row of the Marshal's open menu in the current scene; the Market-services panel then opens it
    /// as it opens the other NPCs' Quest rows.
    /// </summary>
    public static bool OpensMarshalQuest(GameSessionContext session, WorldSnapshot world, int target, ushort task) =>
        _rule == TownFixesTestingRule.MarshalQuest && task == CityMarketWindowWireCodec.QuestTask &&
        CityMarketServices.IsOpenRow(session, world, target, task, MarshalRole);
}
