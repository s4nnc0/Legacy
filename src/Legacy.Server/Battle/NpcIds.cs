using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The NPC ids of a battle's world.</summary>
public static class NpcIds
{
    /// <summary>The first NPC id.</summary>
    public const ushort First = CampaignNpcPlanner.FirstNpcRole;

    /// <summary>The last NPC id of the shared numbering: the client's last role record (128 records, 7-bit role fields).</summary>
    public const ushort LastShared = CampaignNpcPlanner.LastRole;

    /// <summary>The ids of the shared numbering: the client's 128 role records.</summary>
    public const int SharedCapacity = 128;

    /// <summary>The ids a world can hold when its ids are not the clients' roles (10-bit ids, as the layout objects).</summary>
    public const int WideCapacity = 1024;

    /// <summary>The shifted numbering: the world id of the shared id <see cref="First"/>.</summary>
    public const int ShiftedFirst = 128;

    /// <summary>The shifted numbering: the step between the world ids of two shared ids that follow each other.</summary>
    public const int ShiftedStep = 7;

    [ThreadStatic]
    private static int t_building;

    private static NpcViewsTestingRule s_views = NpcViewsTestingRule.Shared;
    private static ushort[] s_pool = PoolOf(NpcViewsTestingRule.Shared);

    /// <summary>The numbering of every world built afterwards (set once at start, with <see cref="SeatWire.Use"/>).</summary>
    public static void Use(NpcViewsTestingRule views)
    {
        s_views = views;
        s_pool = PoolOf(views);
    }

    /// <summary>The rule whose numbering the worlds use.</summary>
    public static NpcViewsTestingRule Views => s_views;

    /// <summary>The world's ids are the shifted numbering (<see cref="World"/>), not the clients' roles.</summary>
    public static bool Shifted => Views == NpcViewsTestingRule.Shifted;

    /// <summary>The ids a world built now holds (the length of every id-indexed array).</summary>
    public static int Capacity => t_building > 0 ? t_building : CapacityOf(Views);

    /// <summary>
    /// An NPC id of the rule's worlds (the members and the lieutenants: 8 up to <see cref="CapacityOf(NpcViewsTestingRule)"/>).
    /// </summary>
    public static bool IsNpcId(ushort id) => id >= First && id < CapacityOf(Views);

    /// <summary>The world's id of the shared numbering's id <paramref name="shared"/> (0..127); the participants keep theirs.</summary>
    public static ushort World(int shared) =>
        Shifted && shared >= First ? (ushort)(ShiftedFirst + (shared - First) * ShiftedStep) : (ushort)shared;

    /// <summary>The shared numbering's id of a world id (0..127), or −1 when the world names no NPC by it.</summary>
    public static int SharedOf(ushort id)
    {
        if (!Shifted || id < First)
            return id <= LastShared ? id : -1;
        var step = id - ShiftedFirst;
        return step >= 0 && step % ShiftedStep == 0 && step / ShiftedStep <= LastShared - First ? First + step / ShiftedStep : -1;
    }

    /// <summary>The world's NPC ids in order (the shared numbering's 8..127): the pool the world hands out.</summary>
    public static ReadOnlySpan<ushort> Pool => s_pool;

    private static ushort[] PoolOf(NpcViewsTestingRule views)
    {
        var pool = new ushort[LastShared - First + 1];
        for (var index = 0; index < pool.Length; index++)
            pool[index] = views == NpcViewsTestingRule.Shifted
                ? (ushort)(ShiftedFirst + index * ShiftedStep)
                : (ushort)(First + index);
        return pool;
    }

    /// <summary>The ids a world of a phase holds.</summary>
    public static int CapacityOf(NpcViewsPhase phase) => phase is NpcViewsPhase.Shifted or NpcViewsPhase.Wide ? WideCapacity : SharedCapacity;

    /// <summary>The most ids a world of the rule holds: shifted builds shifted worlds, wide and auto may build wide ones.</summary>
    public static int CapacityOf(NpcViewsTestingRule rule) =>
        rule is NpcViewsTestingRule.Shifted or NpcViewsTestingRule.Wide or NpcViewsTestingRule.Auto ? WideCapacity : SharedCapacity;

    /// <summary>The phase of a world built outside a match: the rule's own (auto's is shared: a match decides auto).</summary>
    public static NpcViewsPhase PhaseOf(NpcViewsTestingRule rule) => rule switch
    {
        NpcViewsTestingRule.Watch => NpcViewsPhase.Watch,
        NpcViewsTestingRule.Permuted => NpcViewsPhase.Permuted,
        NpcViewsTestingRule.Shifted => NpcViewsPhase.Shifted,
        NpcViewsTestingRule.Wide => NpcViewsPhase.Wide,
        _ => NpcViewsPhase.Shared,
    };

    /// <summary>The end of the overflow ids 8..119 under wide: the first lieutenant's record (120 + master).</summary>
    public const int WideOverflowEnd = 120;

    private static readonly ushort[] s_wideOrder = [.. Enumerable.Range(SharedCapacity, WideCapacity - SharedCapacity)
        .Concat(Enumerable.Range(First, WideOverflowEnd - First)).Select(id => (ushort)id)];

    /// <summary>The order a world of a phase hands its NPC ids out in: the wide order under wide, else the numbering's pool.</summary>
    public static ushort[] PoolOf(NpcViewsPhase phase) => phase switch
    {
        NpcViewsPhase.Wide => [.. s_wideOrder],
        NpcViewsPhase.Shifted => PoolOf(NpcViewsTestingRule.Shifted),
        _ => PoolOf(NpcViewsTestingRule.Shared),
    };

    /// <summary>A world being built: its phase, and the capacity the arrays of its fields' initializers take meanwhile.</summary>
    public readonly struct WorldBuild(NpcViewsPhase phase, int before)
    {
        /// <summary>The world's fields are built: the arrays made afterwards take the numbering's capacity again; its phase.</summary>
        public NpcViewsPhase End()
        {
            t_building = before;
            return phase;
        }
    }

    public static WorldBuild BeginWorld(NpcViewsPhase phase)
    {
        var before = t_building;
        t_building = CapacityOf(phase);
        return new WorldBuild(phase, before);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose()
        {
            _end?.Invoke();
            _end = null;
        }
    }
}

/// <summary>
/// One materialized group of the battle world: its layout object, the ids of its members (the leader last, the others in member order) and
/// the Life the clients will hold.
/// </summary>
public sealed record ArenaNpcGroup(CampaignMeleeObject Object, ushort LeaderRole, IReadOnlyList<ushort> SubordinateRoles,
    ushort LeaderHealth, ushort SubordinateHealth)
{
    public byte Team => Object.Team;

    public bool Equals(ArenaNpcGroup? other) =>
        other is not null && Object == other.Object && LeaderRole == other.LeaderRole &&
        SubordinateRoles.SequenceEqual(other.SubordinateRoles) && LeaderHealth == other.LeaderHealth &&
        SubordinateHealth == other.SubordinateHealth;

    public override int GetHashCode() => HashCode.Combine(Object, LeaderRole);

    public static ArenaNpcGroup Of(CampaignNpcSource source, ushort leader, IReadOnlyList<ushort> subordinates)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ArenaNpcGroup(
            new CampaignMeleeObject(source.ObjectId, source.Prototype, (ushort)source.X, (ushort)source.Z, source.Heading, source.Team),
            leader, subordinates, source.LeaderHealth, source.SubordinateHealth);
    }
}
