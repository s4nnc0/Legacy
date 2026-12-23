namespace Legacy.Server.Battle;

/// <summary>One seat's names for the NPC ids of the world: the role its client holds for an id.</summary>
public sealed partial class SeatView
{
    /// <summary>The roles a seat's permutation moves: 8..119 (the lieutenants' 120..127 stay).</summary>
    public const int PermutedRoles = 112;

    /// <summary>The permutation's factor (prime to <see cref="PermutedRoles"/>, so the map is one to one).</summary>
    public const int Factor = 45;

    private const int Records = 128;
    private const int FirstRole = NpcIds.First, EndRole = NpcIds.First + PermutedRoles;

    /// <summary>The quarantine of the views made from now on.</summary>
    private static TimeSpan s_quarantine = CampaignBattleRuntime.RoleQuarantine;

    /// <summary>The shared numbering: the id is the role, on every seat.</summary>
    public static SeatView Shared { get; } = new();

    private readonly byte[]? _local;
    private readonly byte[]? _shared;
    private readonly bool[]? _held;
    private readonly DateTimeOffset[]? _freedAt;
    private readonly Func<DateTimeOffset>? _clock;

    /// <summary>How long a role freed by S2C 33 stays the seat's.</summary>
    private readonly TimeSpan _quarantine = s_quarantine;

    /// <summary>
    /// The quarantine of the views made from now on (<see cref="ArenaNpcField.UseRoleQuarantineRule"/> gives it with its rule).
    /// </summary>
    internal static void UseQuarantine(TimeSpan quarantine) => s_quarantine = quarantine;

    /// <summary>How long a role freed by S2C 33 stays the seat's (the view's quarantine, for the lines that name it).</summary>
    internal TimeSpan Quarantine => _quarantine;

    private SeatView()
    {
        Seat = -1;
    }

    private SeatView(int seat, Func<DateTimeOffset> clock)
    {
        Seat = seat;
        _clock = clock;
        _local = new byte[Records];
        _shared = new byte[Records];
        _held = new bool[Records];
        _freedAt = new DateTimeOffset[Records];
        for (var shared = 0; shared < Records; shared++)
        {
            var local = LocalOf(seat, shared);
            _local[shared] = local;
            _shared[local] = (byte)shared;
        }
    }

    /// <summary>The seat of an own view; −1 for <see cref="Shared"/>.</summary>
    public int Seat { get; }

    /// <summary>The view is a seat's own (not the shared numbering).</summary>
    public bool Own => _local is not null || _wide is not null;

    /// <summary>A seat's own view: every group of the world under the seat's permutation (<see cref="LocalOf"/>).</summary>
    public static SeatView Permuted(int seat, Func<DateTimeOffset> clock)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(seat));
        ArgumentNullException.ThrowIfNull(clock);
        return new SeatView(seat, clock);
    }

    /// <summary>The role of the shared numbering's id <paramref name="shared"/> (0..127) on a seat's own view.</summary>
    public static byte LocalOf(int seat, int shared)
    {
        if (shared is < NpcIds.First or >= NpcIds.First + PermutedRoles)
            return (byte)shared;
        return (byte)(NpcIds.First + (Factor * (shared - NpcIds.First) + 4 * seat + 1) % PermutedRoles);
    }

    /// <summary>The seat's role for a world id; false when the seat's client holds no role for it.</summary>
    public bool TryLocal(ushort id, out byte role)
    {
        if (_wide is { } wide)
            return WideTryLocal(wide, id, out role);
        if (_local is null)
        {
            role = (byte)id;
            return true;
        }
        var shared = NpcIds.SharedOf(id);
        if (shared < 0)
        {
            role = 0;
            return false;
        }
        role = _local[shared];
        return true;
    }

    /// <summary>The world id of a role the seat's client named (an NPC role, a lieutenant's; a participant's role is its own).</summary>
    public ushort Global(byte role) => _wide is { } wide ? WideGlobal(wide, role) : _shared is null || role >= Records ? role : NpcIds.World(_shared[role]);

    /// <summary>Whether a role the seat's client reported is one it holds.</summary>
    public bool Holds(byte role, DateTimeOffset now)
    {
        if (_wide is { } wide)
            return WideHolds(wide, role, now);
        if (_held is null || role < NpcIds.First || role >= NpcIds.First + PermutedRoles)
            return true;
        return _held[role] || _freedAt![role] != default && now - _freedAt[role] < _quarantine;
    }

    /// <summary>
    /// The group as the seat's event 29 names it (<see cref="CampaignBattleCodec.BuildNpcGroup"/>), or null when the seat holds no role for
    /// one of its members.
    /// </summary>
    public CampaignNpcGroup? Render(ArenaNpcGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!TryLocal(group.LeaderRole, out var leader))
            return null;
        var subordinates = new byte[group.SubordinateRoles.Count];
        for (var index = 0; index < subordinates.Length; index++)
            if (!TryLocal(group.SubordinateRoles[index], out subordinates[index]))
                return null;
        if (_held is not null)
        {
            Hold(leader);
            foreach (var role in subordinates)
                Hold(role);
        }
        return new CampaignNpcGroup(group.Object, leader, subordinates, group.LeaderHealth, group.SubordinateHealth);
    }

    /// <summary>The seat's roles of the ids it holds, in order (the ids it holds no role for left out).</summary>
    public List<byte> Locals(IEnumerable<ushort> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var roles = new List<byte>();
        foreach (var id in ids)
            if (TryLocal(id, out var role))
                roles.Add(role);
        return roles;
    }

    /// <summary>The seat's roles of the ids its event 33 frees, in order (<see cref="Locals"/>).</summary>
    public List<byte> Retire(IEnumerable<ushort> ids)
    {
        if (_wide is { } wide)
            return WideRetire(wide, ids);
        var roles = Locals(ids);
        if (_held is null)
            return roles;
        var now = _clock!();
        foreach (var role in roles)
            if (role is >= FirstRole and < EndRole && _held[role])
            {
                _held[role] = false;
                _freedAt![role] = now;
            }
        return roles;
    }

    /// <summary>
    /// A new population of the seat (a new Battle connection): the seat holds no NPC role until an S2C 29 to it names one again.
    /// </summary>
    public void Reset()
    {
        if (_wide is { } wide)
        {
            WideReset(wide);
            return;
        }
        if (_held is null)
            return;
        Array.Clear(_held);
        Array.Clear(_freedAt!);
    }

    private void Hold(byte role)
    {
        if (role is < FirstRole or >= EndRole)
            return;
        _held![role] = true;
        _freedAt![role] = default;
    }
}
