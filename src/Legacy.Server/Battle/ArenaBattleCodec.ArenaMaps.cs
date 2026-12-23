using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>An Arena battle (mode 16) on Stronghold or Stronghold 2 (<see cref="ArenaMapsTestingRule"/>).</summary>
public static partial class ArenaBattleCodec
{
    private static volatile ArenaMapsTestingRule _arenaMaps = ArenaMapsTestingRule.ShuiXian;

    /// <summary>The terrains of the Arena (testing.arenaMaps), as this process holds it.</summary>
    public static ArenaMapsTestingRule ArenaMapsRule => _arenaMaps;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void UseArenaMaps(ArenaMapsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.arenaMaps must be shuiXian, stronghold, bothStrongholds or retailMelee.");
        _arenaMaps = rule;
    }

    /// <summary>
    /// An Arena battle (mode 16, the Confront variant) on Stronghold (9) or Stronghold 2 (19) under a rule other than shuiXian.
    /// </summary>
    public static bool IsStrongholdArena(ArenaRules rules) =>
        _arenaMaps == ArenaMapsTestingRule.AllMaps ? rules.Mode == ArenaMode && BattleLayoutRandomizer.UsesFieldFeatures(rules) && ArenaProtocol.AllMapsField(rules.Map) :
        _arenaMaps == ArenaMapsTestingRule.RetailMelee ? rules.Mode == ArenaMode && BattleLayoutRandomizer.UsesFieldFeatures(rules) && MeleeMaps.IsRetailTerrain(rules.Map) :
        _arenaMaps != ArenaMapsTestingRule.ShuiXian && rules.Mode == ArenaMode && BattleLayoutRandomizer.UsesFieldFeatures(rules) &&
        rules.Map is ArenaProtocol.StrongholdMap or ArenaProtocol.StrongholdTwoMap;

    /// <summary>The world records of such a battle as a melee's: the field officers' names, their Life, the short bars.</summary>
    internal static void StrongholdArenaOfficers(byte[] world, ArenaRules rules)
    {
        NameFieldOfficers(world);
        WriteOfficerLife(world, rules.Layouts);
        OfficerLifeBars.WriteClientLife(world, OfficerLifeBars.ShortFor(rules));
    }
}
