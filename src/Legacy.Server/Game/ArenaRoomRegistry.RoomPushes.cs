namespace Legacy.Server.Game;

/// <summary>The room as a push of <see cref="Configuration.RoomPushesTestingRule.Serialized"/> reads it.</summary>
public static partial class ArenaRoomRegistry
{
    /// <summary>
    /// One member as the push saw it, Slot being its row (<see cref="RowOf"/>); <see cref="Member"/> is kept only to find its character.
    /// </summary>
    internal readonly record struct PushSeat(Member Member, long ConnectionId, int Account, int Character, int Team, int Slot,
        bool Ready, MemberPhase Phase, SeatPick? Pick, int PeerId);

    /// <summary>The room at one moment: its phase, its generation and its members in the registry's order.</summary>
    internal sealed record PushView(RoomPhase Phase, long Generation, PushSeat[] Seats);

    /// <summary>The members, their Ready, phase and choice, the room's phase and generation, under one lock.</summary>
    internal static PushView PushViewOf(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            var list = room.MemberList;
            var seats = new PushSeat[list.Count];
            for (var index = 0; index < seats.Length; index++)
            {
                var member = list[index];
                seats[index] = new PushSeat(member, member.ConnectionId, member.Account, member.Character, member.Team,
                    RowOf(list, member), member.Ready, member.Phase, member.Pick, member.PeerId);
            }
            return new PushView(room.Phase, room.Generation, seats);
        }
    }

    /// <summary>The room's generation now: what a push was decided under.</summary>
    internal static long GenerationOf(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms)) return room.Generation;
    }
}
