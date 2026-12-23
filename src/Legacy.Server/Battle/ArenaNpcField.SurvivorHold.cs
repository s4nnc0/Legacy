using System.Globalization;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static SurvivorHoldTestingRule _survivorHoldRule = SurvivorHoldTestingRule.Off;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseSurvivorHoldRule(SurvivorHoldTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.survivorHold must be off or near.");
        _survivorHoldRule = rule;
    }

    public static SurvivorHoldTestingRule SurvivorHoldRule => _survivorHoldRule;

    /// <summary>Authored units from a player within which a survivor holds its formation: the garrison's pin.</summary>
    public const int NearHoldRadius = GarrisonPinRadius;

    /// <summary>The <c>troop hold:</c> lines of one field.</summary>
    public const int HoldLineLimit = 150;

    private readonly SurvivorHoldTestingRule _survivorHold = _survivorHoldRule;
    private readonly bool[] _nearLogged = new bool[ObjectLimit];
    private int _holdLines;

    /// <summary>Whether the match's mode takes the near hold: every mode but Arena (16), set by the match.</summary>
    public bool NearHoldMode { get; set; } = true;

    private bool NearHold => _survivorHold == SurvivorHoldTestingRule.Near && NearHoldMode;

    /// <summary>The start line of the rule.</summary>
    public static string SurvivorHoldStartLine(SurvivorHoldTestingRule rule, TroopSurvivorTestingRule survivors) =>
        $"Survivor hold: {rule} (" + (rule == SurvivorHoldTestingRule.Near
            ? $"a formation whose captain fell waits only for a survivor within {NearHoldRadius} of a player or at a place no client " +
              $"reported, and {SurvivorGrace.TotalSeconds:0} s after its last fight; when its time comes the farther survivors leave " +
              "(event 33) and the whole formation comes back; every mode but Arena; a troop hold: line with the survivors' " +
              $"distances when a hold starts and when the distance lets it go, at most {HoldLineLimit} a match"
            : "a kept formation waits while any survivor stands") +
        (rule == SurvivorHoldTestingRule.Near && survivors == TroopSurvivorTestingRule.Retire ? "; no effect: troopSurvivors is retire" : "") +
        ").";

    /// <summary>Under near: whether a kept formation still waits.</summary>
    private bool HoldsNear(Group group, DateTimeOffset now)
    {
        var distances = new List<int>();
        var near = false;
        for (var member = 0; member < group.Roles.Length; member++)
        {
            if (!group.Alive[member] || group.Roles[member] == 0)
                continue;
            var distance = RoleDistance is { } measure ? measure(group.Roles[member]) : -1;
            distances.Add(distance);
            if (distance < 0 || distance <= NearHoldRadius)
                near = true;
        }
        var hold = near || now - group.LastFight < SurvivorGrace;
        var slot = group.Source.ObjectId < _nearLogged.Length ? group.Source.ObjectId : 0;
        if (!hold)
        {
            if (distances.Count > 0)
                HoldLine(group, held: false, distances);
            _nearLogged[slot] = false;
        }
        else if (distances.Count > 0 && !_nearLogged[slot])
        {
            HoldLine(group, held: true, distances);
            _nearLogged[slot] = true;
        }
        return hold;
    }

    /// <summary>One <c>troop hold:</c> line, at most <see cref="HoldLineLimit"/> a field.</summary>
    private void HoldLine(Group group, bool held, List<int> distances)
    {
        if (_holdLines >= HoldLineLimit || Log is not { } log)
            return;
        _holdLines++;
        var places = string.Join(", ", distances.Select(distance => distance < 0 ? "unknown" : distance.ToString(CultureInfo.InvariantCulture)));
        log($"troop hold: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}, " + (held
            ? $"held (near): {distances.Count} survivor(s) at {places} from the nearest player"
            : $"let go (near): {distances.Count} survivor(s) at {places} from the nearest player, all beyond {NearHoldRadius}; they leave with the return"));
    }
}
