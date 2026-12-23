namespace Legacy.Server.Game;

/// <summary>The Battle Preparations state of a seat: the weapon page the member was last sent and the choice its 080C confirmed.</summary>
public static partial class ArenaRoomRegistry
{
    /// <summary>
    /// A confirmed choice: the weapon copy (instance and catalog id, both 0 when the seat keeps the saved weapon) and the special and
    /// support items (0 for none).
    /// </summary>
    public sealed record SeatPick(int WeaponInstanceId, ushort WeaponCatalogId, ushort SpecialItemId, ushort SupportItemId)
    {
        public static readonly SeatPick None = new(0, 0, 0, 0);

        public bool HasWeapon => WeaponCatalogId != 0;

        /// <summary>The lent lieutenant's list index (<see cref="LieutenantCatalog"/>); 0 none.</summary>
        public byte Lieutenant { get; init; }
    }

    /// <summary>One row of the weapon page: the token of its record and the copy it stands for.</summary>
    public readonly record struct IssuedWeapon(int InstanceId, ushort CatalogId);

    public enum PickOutcome { Unchanged, Changed, Refused }

    public sealed partial class Member
    {
        /// <summary>The confirmed Battle Preparations choice; null keeps the saved equipment.</summary>
        public SeatPick? Pick { get; internal set; }

        /// <summary>The last weapon page sent to this member, by token.</summary>
        internal IReadOnlyDictionary<byte, IssuedWeapon> IssuedWeapons { get; set; } = new Dictionary<byte, IssuedWeapon>();
    }

    /// <summary>Replaces the member's weapon page; an older page's tokens stop resolving.</summary>
    public static void Issue(Member member, IReadOnlyDictionary<byte, IssuedWeapon> page)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(page);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms)) member.IssuedWeapons = page;
    }

    public static bool TryIssued(Member member, byte token, out IssuedWeapon weapon)
    {
        ArgumentNullException.ThrowIfNull(member);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms)) return member.IssuedWeapons.TryGetValue(token, out weapon);
    }

    public static PickOutcome TrySetPick(Room room, Member member, SeatPick pick, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(room);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(pick);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            refusal = room.Phase != RoomPhase.Open ? $"room is {room.Phase}"
                : !Rooms.TryGetValue(room.Id, out var current) || !ReferenceEquals(current, room) ? "room is closed"
                : !room.MemberList.Contains(member) ? "no longer in the room"
                : member.Phase != MemberPhase.Described ? $"member is {member.Phase}"
                : member.Ready ? "member is ready"
                : "";
            if (refusal.Length > 0)
                return PickOutcome.Refused;
            if ((member.Pick ?? SeatPick.None) == pick)
                return PickOutcome.Unchanged;
            member.Pick = pick;
            return PickOutcome.Changed;
        }
    }
}
