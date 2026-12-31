using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static partial class ArenaProtocol
{
    private static GearStatsTestingRule _gearRule = GearStatsTestingRule.Off;

    /// <summary>The rule of every launch afterwards (set once at start).</summary>
    public static void UseGearRule(GearStatsTestingRule rule) => _gearRule = rule;

    public static GearStatsTestingRule GearRule => _gearRule;

    private static GearResistTestingRule _resistRule = GearResistTestingRule.Off;

    /// <summary>The resistance rule of every launch and match afterwards (set once at start).</summary>
    public static void UseGearResistRule(GearResistTestingRule rule) => _resistRule = rule;

    public static GearResistTestingRule GearResistRule => _resistRule;

    internal static ParticipantLoadout? WithGear(ParticipantLoadout? loadout)
    {
        if (loadout is null || _gearRule == GearStatsTestingRule.Off && _resistRule == GearResistTestingRule.Off)
            return loadout;
        var gear = _gearRule == GearStatsTestingRule.Off ? GearStatLine.Zero : GearOf(loadout);
        var resist = _resistRule == GearResistTestingRule.Off ? GearResist.None : GearResist.Of(Worn(loadout));
        if (!gear.IsZero || !resist.IsEmpty)
            ConsoleLog.Info($"Arena launch: {loadout.Character.Name} wears gear {WornOf(loadout)}: {gear}, resistance {resist}.");
        return loadout with { Gear = gear, Resist = resist };
    }

    // A profile replaces (never stacks with) the catalog's seven additive stats.
    internal static GearStatLine GearOf(ParticipantLoadout loadout) =>
        GearSets.TryEffective(loadout.Character, out var set) ? set.Total : GearStats.Sum(Worn(loadout));

    private static ushort[] Worn(ParticipantLoadout loadout)
    {
        var worn = loadout.Character;
        return [worn.HeadEquipmentId, worn.TorsoEquipmentId, worn.ArmsEquipmentId, worn.LegsEquipmentId, worn.CapeEquipmentId];
    }

    private static string WornOf(ParticipantLoadout loadout) => string.Join("/", Worn(loadout));
}
