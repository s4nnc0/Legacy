using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Under auto a Confront runs wide with this many players or more.</summary>
    public const int AutoPlayers = 2;

    /// <summary>
    /// The phase this match runs (decided once, when it was built; its NPC field runs the same, <see cref="ArenaNpcField.Phase"/>).
    /// </summary>
    internal NpcViewsPhase ViewsPhase { get; }

    public static NpcViewsPhase PhaseOf(NpcViewsTestingRule rule, byte mode, int players) => rule switch
    {
        NpcViewsTestingRule.Watch => NpcViewsPhase.Watch,
        NpcViewsTestingRule.Permuted => NpcViewsPhase.Permuted,
        NpcViewsTestingRule.Shifted => NpcViewsPhase.Shifted,
        NpcViewsTestingRule.Wide => NpcViewsPhase.Wide,
        NpcViewsTestingRule.Auto => mode is 0 or 1 && players >= AutoPlayers ? NpcViewsPhase.Wide : NpcViewsPhase.Shared,
        _ => NpcViewsPhase.Shared,
    };

    /// <summary>The world a match is being built in.</summary>
    private readonly struct ViewsWorld(NpcIds.WorldBuild build)
    {
        public static ViewsWorld Begin(ArenaRules? rules, IReadOnlyList<ArenaParticipant>? participants) =>
            new(NpcIds.BeginWorld(PhaseOf(NpcIds.Views, (rules ?? ArenaRules.Arena).Mode, participants?.Count ?? 0)));

        public NpcViewsPhase End() => build.End();
    }

    private DateTimeOffset ViewEngagedAt(ushort id, int seat) =>
        seat is >= 0 and < ArenaBattleCodec.RoleCount && (long)id * ArenaBattleCodec.RoleCount + seat < _engagedAt.Length
            ? _engagedAt[id * ArenaBattleCodec.RoleCount + seat]
            : DateTimeOffset.MinValue;

    private bool ViewHandoverPending(int seat, ushort id)
    {
        var pending = false;
        HandoverPending(seat, id, ref pending);
        return pending;
    }

    private int ViewSeatDistance(ushort id, int seat)
    {
        var distance = -1;
        RoleDistanceToSeat(id, seat, ref distance);
        return distance;
    }
}
