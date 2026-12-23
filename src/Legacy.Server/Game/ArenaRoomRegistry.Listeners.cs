using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static partial class ArenaRoomRegistry
{
    internal static void HoldMembers(ReadOnlySpan<long> connections, ReadOnlySpan<int> characters, Span<bool> held)
    {
        if (characters.Length != connections.Length || held.Length != connections.Length)
            throw new ArgumentException("one character and one answer per connection");
        held.Clear();
        if (connections.IsEmpty)
            return;
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            foreach (var room in Rooms.Values)
                foreach (var member in room.MemberList)
                    for (var index = 0; index < connections.Length; index++)
                        if (member.ConnectionId == connections[index] && member.Character == characters[index])
                            held[index] = true;
        }
    }
}
