using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public static partial class BattleBaseElements
{
    private static BaseTypesTestingRule _typesRule = BaseTypesTestingRule.Kind;

    /// <summary>The rule of every battle launched afterwards (set once at start).</summary>
    public static void UseTypesRule(BaseTypesTestingRule rule) => _typesRule = rule;

    public static BaseTypesTestingRule TypesRule => _typesRule;

    /// <summary>Hook: a draw from 0 to the bound, exclusive.</summary>
    internal static Func<int, int> TypeRoll { get; set; } = bound => Random.Shared.Next(bound);

    public const byte Captain = 1, Troops = 2, Tower = 3, Officer = 4, Tank = 6;

    private static readonly byte[] PairTypes = [Captain, Troops, Tower, Officer, Tank];
    private static readonly byte[] NeutralTypes = [Captain, Troops, Tower, Tank];

    /// <summary>The bases with their types for this battle: unchanged under Kind, drawn under Pairs.</summary>
    public static IReadOnlyList<CampaignMeleeBase> DrawTypes(IReadOnlyList<CampaignMeleeBase> bases)
    {
        ArgumentNullException.ThrowIfNull(bases);
        if (_typesRule != BaseTypesTestingRule.Pairs || bases.Count == 0)
            return bases;
        var pairs = new Dictionary<int, byte>();
        var drawn = bases.Select(item =>
        {
            if (item.IsSupply || item.IsFake)
                return item;
            if (item.Side is 2 or 3)
            {
                if (!pairs.TryGetValue(item.Kind, out var type))
                    pairs[item.Kind] = type = PairTypes[TypeRoll(PairTypes.Length)];
                return item with { AssignedType = type };
            }
            return item with { AssignedType = NeutralTypes[TypeRoll(NeutralTypes.Length)] };
        }).ToArray();
        ConsoleLog.Info("Base types drawn for the battle: " + string.Join(", ", drawn.Select(item =>
            $"base {item.Index} side {item.Side} kind {item.Kind} = {NameOf(item.Type)}")) + ".");
        return drawn;
    }

    public static string NameOf(byte type) => type switch
    {
        0 => "fake camp",
        Captain => "Captain",
        Troops => "Troops",
        Tower => "Tower",
        Officer => "Officer",
        5 => "Supply",
        Tank => "Tank",
        _ => $"type {type}",
    };
}
