using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static partial class ArenaRoomRegistry
{
    /// <summary>
    /// Sets the choice (<paramref name="commit"/>, one entry of a dictionary; never a disk operation) under the same room gate used by
    /// TryLaunch.
    /// </summary>
    internal static bool TryCommitGearSet(GameSessionContext session, Room room, Member member, Action commit)
    {
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (session.PendingSceneKey != 0 || session.CurrentSceneKey != ArenaProtocol.RoomSceneKey ||
                !Rooms.TryGetValue(room.Id, out var current) || !ReferenceEquals(current, room) ||
                room.Phase is not (RoomPhase.Open or RoomPhase.Countdown) ||
                member.Phase != MemberPhase.Described || !room.MemberList.Contains(member) ||
                member.ConnectionId != session.ConnectionId || member.Account != session.AccountId ||
                member.Character != session.CharacterId)
                return false;
            commit();
            return true;
        }
    }
}
