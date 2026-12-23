namespace Legacy.Server.Battle;

public sealed partial class SeatView
{
    /// <summary>The world id a role of no NPC reads as (above every world's capacity).</summary>
    public const ushort NoneId = ushort.MaxValue;

    private const int FirstLieutenantRecord = 120;

    private Bindings? _wide;

    /// <summary>The view is a seat's own under wide (bound groups, not every group of the world).</summary>
    public bool IsWide => _wide is not null;

    /// <summary>A seat's own view under wide: nothing bound yet.</summary>
    public static SeatView Wide(int seat, Func<DateTimeOffset> clock)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(seat));
        ArgumentNullException.ThrowIfNull(clock);
        return new SeatView(seat, clock, wide: true);
    }

    private SeatView(int seat, Func<DateTimeOffset> clock, bool wide)
    {
        Seat = seat;
        _clock = clock;
        _wide = wide ? new Bindings() : null;
    }

    public void Bind(ushort id, byte role) => Bind(id, role, _clock!());

    public void Bind(ushort id, byte role, DateTimeOffset now)
    {
        var wide = _wide ?? throw new InvalidOperationException("Bind: the view is not a seat's own view under wide.");
        if (role < NpcIds.First || role >= Records || wide.Bound[role] || now < wide.FreeAt[role])
            throw new InvalidOperationException($"Bind: role {role} of p{Seat} is not free at this time.");
        if (id < NpcIds.First || id >= NpcIds.WideCapacity || id is >= FirstLieutenantRecord and < Records || wide.Local[id] != 0)
            throw new InvalidOperationException($"Bind: world id {id} cannot take a role of p{Seat}.");
        wide.Bound[role] = true;
        wide.Global[role] = id;
        wide.Local[id] = role;
        wide.FreeAt[role] = default;
        wide.Count++;
    }

    /// <summary>
    /// Frees a bound role (its S2C 33): the world id it named is unbound now, the role comes free after the view's quarantine and reads as
    /// that id until then; the id, or <see cref="NoneId"/>.
    /// </summary>
    public ushort Release(byte role, DateTimeOffset now)
    {
        var wide = _wide ?? throw new InvalidOperationException("Release: the view is not a seat's own view under wide.");
        if (role >= Records || !wide.Bound[role])
            return NoneId;
        var id = wide.Global[role];
        wide.Bound[role] = false;
        wide.Local[id] = 0;
        wide.Freed[role] = id;
        wide.FreeAt[role] = now + _quarantine;
        wide.Count--;
        return id;
    }

    /// <summary>The roles bound now (8..127, in order).</summary>
    public IEnumerable<byte> BoundRoles()
    {
        if (_wide is not { } wide)
            yield break;
        for (var role = NpcIds.First; role < Records; role++)
            if (wide.Bound[role])
                yield return (byte)role;
    }

    /// <summary>The world id a bound role names, or <see cref="NoneId"/>.</summary>
    public ushort BoundId(byte role) => _wide is { } wide && role < Records && wide.Bound[role] ? wide.Global[role] : NoneId;

    /// <summary>The roles bound now.</summary>
    public int BoundCount => _wide?.Count ?? 0;

    public int Available(DateTimeOffset now, int lieutenants)
    {
        if (_wide is not { } wide)
            return 0;
        var free = 0;
        for (var role = NpcIds.First; role < Records; role++)
            if (Takes(wide, role, now, lieutenants))
                free++;
        return free;
    }

    /// <summary>The seat's roles in their quarantine at <paramref name="now"/> (freed by S2C 33 less than the quarantine ago).</summary>
    public int Quarantined(DateTimeOffset now)
    {
        if (_wide is not { } wide)
            return 0;
        var held = 0;
        for (var role = NpcIds.First; role < Records; role++)
            if (!wide.Bound[role] && now < wide.FreeAt[role])
                held++;
        return held;
    }

    /// <summary>
    /// The lowest role an NPC member may take at <paramref name="now"/> (<see cref="Available"/>); false when none is free.
    /// </summary>
    public bool TryTakeFree(DateTimeOffset now, int lieutenants, out byte role)
    {
        role = 0;
        if (_wide is not { } wide)
            return false;
        for (var free = NpcIds.First; free < Records; free++)
            if (Takes(wide, free, now, lieutenants))
            {
                role = (byte)free;
                return true;
            }
        return false;
    }

    private static bool Takes(Bindings wide, int role, DateTimeOffset now, int lieutenants) =>
        !wide.Bound[role] && now >= wide.FreeAt[role] &&
        (role < FirstLieutenantRecord || (lieutenants & (1 << (role - FirstLieutenantRecord))) == 0);

    private bool WideTryLocal(Bindings wide, ushort id, out byte role)
    {
        if (id < NpcIds.First || id is >= FirstLieutenantRecord and < Records)
        {
            role = (byte)id;
            return true;
        }
        role = id < NpcIds.WideCapacity ? wide.Local[id] : (byte)0;
        return role != 0;
    }

    private ushort WideGlobal(Bindings wide, byte role)
    {
        if (role < NpcIds.First || role >= Records)
            return role;
        if (wide.Bound[role])
            return wide.Global[role];
        if (wide.FreeAt[role] != default && _clock!() < wide.FreeAt[role])
            return wide.Freed[role];
        return role >= FirstLieutenantRecord ? role : NoneId;
    }

    private static bool WideHolds(Bindings wide, byte role, DateTimeOffset now) =>
        role < NpcIds.First || role < Records && (wide.Bound[role] || wide.FreeAt[role] != default && now < wide.FreeAt[role] ||
            role >= FirstLieutenantRecord);

    private List<byte> WideRetire(Bindings wide, IEnumerable<ushort> ids)
    {
        var roles = new List<byte>();
        var now = _clock!();
        foreach (var id in ids)
        {
            if (!WideTryLocal(wide, id, out var role))
                continue;
            roles.Add(role);
            if (role < Records && wide.Bound[role])
                Release(role, now);
        }
        return roles;
    }

    private static void WideReset(Bindings wide)
    {
        Array.Clear(wide.Bound);
        Array.Clear(wide.Global);
        Array.Clear(wide.Local);
        Array.Clear(wide.Freed);
        Array.Clear(wide.FreeAt);
        wide.Count = 0;
    }

    /// <summary>The bindings of a seat's own view under wide.</summary>
    private sealed class Bindings
    {
        public readonly byte[] Local = new byte[NpcIds.WideCapacity];
        public readonly ushort[] Global = new ushort[Records];
        public readonly bool[] Bound = new bool[Records];
        public readonly ushort[] Freed = new ushort[Records];
        public readonly DateTimeOffset[] FreeAt = new DateTimeOffset[Records];
        public int Count;
    }
}
