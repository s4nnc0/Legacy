using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopReturnTestingRule _returnRule = TroopReturnTestingRule.Queue;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseReturnRule(TroopReturnTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopReturn must be queue, first or firstShown.");
        _returnRule = rule;
    }

    public static TroopReturnTestingRule ReturnRule => _returnRule;

    /// <summary>Authored units from the player to the formation's home (the nearest ring).</summary>
    public const int ReturnRadius = NearestRing;

    /// <summary>The returned formations a blocked player asks room for in one step: at most 10 roles of event 33 for them.</summary>
    public const int ReturnsPerStep = 2;

    private const int ReturnLineLimit = 100;

    private readonly TroopReturnTestingRule _return = _returnRule;

    /// <summary>The returned formations each player has at the head of its list in the current step (index = player).</summary>
    private HashSet<Group>[] _returnHeads = [];

    private HashSet<Group>? _returnLogged;
    private int _returnLines;

    /// <summary>
    /// Whether the Campaign runtime sends event 15 in the step of a formation's return (CampaignBattleRuntime.TroopMap.cs).
    /// </summary>
    internal static bool CampaignShown => _returnRule == TroopReturnTestingRule.FirstShown;

    private bool ReturnsFirst => _return != TroopReturnTestingRule.Queue;

    /// <summary>The start line of the rule.</summary>
    public static string ReturnStartLine(TroopReturnTestingRule rule, NpcStreamingTestingRule streaming) =>
        $"Troop return: {rule} (" + rule switch
        {
            TroopReturnTestingRule.Queue =>
                "a returned formation waits in its player's list like any group: rings of 20, officers first, then the distance",
            _ =>
                $"a returned formation whose home is within {ReturnRadius} of a player goes right after that player's garrison and the " +
                "officers of its nearest ring, the nearest first; those players choose after the garrison's; a blocked player asks room " +
                $"for up to {ReturnsPerStep} of them at once; the pins, the evictions, the quarantine and the " +
                $"{FieldTroopReturn.TotalSeconds:0} s / {BaseTroopReturn.TotalSeconds:0} s timers unchanged" +
                (rule == TroopReturnTestingRule.FirstShown
                    ? "; in Confront and the Arena as first, where the dots of the overview map are testing.troopMap shared or npcViews wide"
                    : ""),
        } + (rule != TroopReturnTestingRule.Queue && streaming == NpcStreamingTestingRule.Radius ? "; no effect: npcStreaming is radius" : "") +
        (rule != TroopReturnTestingRule.FirstShown ? ""
            : "; in a Campaign battle, under every npcStreaming, a returned formation's dot comes back in the step of its return, near the player or not: " +
              "event 33 for its fallen roles, a troops base's event 8, then event 15, at most " +
              $"{CampaignBattleRuntime.ShownPerStep} formations a step") + ").";

    private Queue<Group> ReturnsFirstQueue(Queue<Group> wanted, HashSet<Group> guards, (int X, int Z) player, int index, int players)
    {
        if (index == 0)
        {
            _returnHeads = new HashSet<Group>[players];
            _returnLogged?.RemoveWhere(group => !group.NeedsRearm);
        }
        var garrison = new List<Group>();
        var back = new List<Group>();
        var rest = new List<Group>();
        foreach (var group in wanted)
        {
            if (guards.Contains(group))
                garrison.Add(group);
            else if (group.NeedsRearm && !group.Active && !group.Defeated && !group.LeaderDown && DistanceTo(group, player) <= ReturnRadius)
                back.Add(group);
            else
                rest.Add(group);
        }
        _returnHeads[index] = [.. back];
        if (back.Count == 0)
            return wanted;
        back = [.. back.OrderBy(group => DistanceTo(group, player))];
        var officers = rest.TakeWhile(group => !group.IsSoldier && DistanceTo(group, player) / NearestRing == 0).Count();
        if (Log is { } log)
            foreach (var group in back)
                if ((_returnLogged ??= []).Add(group) && _returnLines < ReturnLineLimit)
                {
                    _returnLines++;
                    log($"return first: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}, home " +
                        $"{DistanceTo(group, player)} from player {index}; {back.Count} returned formation(s) after {garrison.Count} garrison " +
                        $"group(s) and {officers} officer(s) in its list");
                }
        return new Queue<Group>(garrison.Concat(rest.Take(officers)).Concat(back).Concat(rest.Skip(officers)));
    }

    /// <summary>
    /// The players in the order they choose: those whose first wanted group is the garrison, then those whose first is a returned
    /// formation, then the others.
    /// </summary>
    private int[] ReturnFirstOrder(int[] order, List<Queue<Group>> wanted, List<HashSet<Group>> guards) =>
        [.. order.OrderBy(index => wanted[index].Count == 0 ? 2 :
            GarrisonFirst && guards[index].Contains(wanted[index].Peek()) ? 0 :
            IsReturnHead(index, wanted[index].Peek()) ? 1 : 2)];

    private bool IsReturnHead(int index, Group group) =>
        index < _returnHeads.Length && _returnHeads[index] is { } heads && heads.Contains(group);

    /// <summary>
    /// What a blocked player asks for when its first wanted group is a returned formation: the first <see cref="ReturnsPerStep"/> of them
    /// in its list not yet come.
    /// </summary>
    private int ReturnsAsked(int index, IEnumerable<Group> queue) =>
        queue.Where(item => !item.Active && IsReturnHead(index, item)).Take(ReturnsPerStep).Sum(item => item.Alive.Count(alive => alive));
}
