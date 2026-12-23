namespace Legacy.Server.Battle;

public enum ExitTier
{
    /// <summary>At 85 or more: outside the client's smallest far plane.</summary>
    Far,

    Mid,

    /// <summary>At 45 to 54 (only for a group the seat must take).</summary>
    Near45,

    /// <summary>Below 45 (only for a group the seat must take when nothing farther leaves).</summary>
    Inner,

    /// <summary>
    /// A group that entered the view less than <see cref="ArenaNpcField.FreshHold"/> ago (the last resort of a group the seat must take).
    /// </summary>
    Fresh,
}

public readonly record struct ViewDelta(IReadOnlyList<ArenaNpcGroup> Entering, IReadOnlyList<(ushort Id, ExitTier Tier)> Leaving)
{
    /// <summary>A step in which nothing enters and nothing leaves.</summary>
    public static readonly ViewDelta Empty = new([], []);
}

/// <summary>The seats' views of the world's groups (testing.npcViews).</summary>
public sealed partial class ArenaNpcField
{
    /// <summary>Every seat (bit s = seat s; 8 participant records 0..7 on every client).</summary>
    public const byte AllSeats = (1 << ArenaBattleCodec.RoleCount) - 1;

    private NpcViewsPhase _phase = NpcViewsPhase.Shared;

    /// <summary>The match's NPC numbering (set once when the match is built; <see cref="NpcViewsPhase.Shared"/> otherwise).</summary>
    public NpcViewsPhase Phase
    {
        get => _phase;
        set => _phase = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "unknown NPC views phase");
    }

    /// <summary>
    /// The groups that leave the seat's full view for a group it wants, in exit order, each with its tier; nothing under a phase without
    /// views.
    /// </summary>
    partial void ChooseExits(int seat, int wanted, bool mandatory, int free, DateTimeOffset now, List<(ushort Id, ExitTier Tier)> exits);

    /// <summary>
    /// The seat's reserve of free roles after its step (only exits of <see cref="ExitTier.Far"/> refill it); unchanged under a phase
    /// without views.
    /// </summary>
    partial void ReserveStep(int seat, DateTimeOffset now, ref int reserveFree);

    /// <summary>
    /// Whether the seat must take a formation that has just returned home near its player; unchanged under a phase without views.
    /// </summary>
    partial void ReturnClass(int seat, ushort objectId, DateTimeOffset now, ref bool mandatory);

    /// <summary>Each seat holds only the groups of its own view (<see cref="NpcViewsPhase.Wide"/>).</summary>
    public bool ViewsOn => _phase == NpcViewsPhase.Wide;

    /// <summary>Whether the seat's client holds the world id.</summary>
    public bool SeatHolds(int seat, ushort id) => ViewsOn
        ? seat is >= 0 and < ArenaBattleCodec.RoleCount && IsWorldId(id) && _roleGroup[id] is { Active: true } held && (held.Holders & (1 << seat)) != 0
        : seat is >= 0 and < ArenaBattleCodec.RoleCount && IsNpcRole(id) && id < _roleGroup.Length && _roleGroup[id] is { Active: true };

    /// <summary>
    /// The seats that hold the group of a layout object (bit s = seat s): under the shared set of roles every seat while the group is
    /// active, none otherwise.
    /// </summary>
    public byte HoldersOf(ushort objectId)
    {
        foreach (var group in _groups)
            if (group.Active && group.Source.ObjectId == objectId)
                return ViewsOn ? (byte)group.Holders : AllSeats;
        return 0;
    }
}
