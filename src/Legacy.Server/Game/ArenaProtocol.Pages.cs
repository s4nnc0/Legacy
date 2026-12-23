using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static partial class ArenaProtocol
{
    private static volatile StrayRoomPagesTestingRule _strayPages = StrayRoomPagesTestingRule.Unanswered;

    public static StrayRoomPagesTestingRule StrayPages => _strayPages;

    public static void UseStrayPages(StrayRoomPagesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.strayRoomPages {rule} is not a rule.");
        _strayPages = rule;
    }

    /// <summary>
    /// The descriptors of one 0809 page, in the order of its ids, for the rooms that still exist with the kind's room mode.
    /// </summary>
    private static List<byte[]> DescribePage(GameSessionContext session, ReadOnlySpan<byte> packet, int count, PvpKind kind,
        IGameRepository repository)
    {
        var descriptors = new List<byte[]>(count);
        if (ArenaRoomRegistry.RoomPages != RoomPagesTestingRule.Indexed)
        {
            for (var index = 0; index < count; index++)
            {
                var id = BinaryPrimitives.ReadInt32BigEndian(packet[(7 + index * 4)..]);
                if (!ArenaRoomRegistry.TryGet(id, out var room) || room.Mode != kind.RoomMode) continue;
                descriptors.Add(ArenaWireCodec.BuildDescriptorBlob(room.Id,
                    ArenaRoomRegistry.Project(room, session.ConnectionId,
                        member => repository.GetCharacter(member.Account, member.Character)),
                    ArenaRoomRegistry.ConfigurationForClient(room)));
            }
            return descriptors;
        }
        var ids = new int[count];
        for (var index = 0; index < count; index++)
            ids[index] = BinaryPrimitives.ReadInt32BigEndian(packet[(7 + index * 4)..]);
        foreach (var room in ArenaRoomRegistry.PageRooms(ids, kind.RoomMode))
            descriptors.Add(ArenaWireCodec.BuildDescriptorBlob(room.Id,
                ArenaRoomRegistry.Project(room, session.ConnectionId,
                    member => repository.GetCharacter(member.Account, member.Character)),
                ArenaRoomRegistry.ConfigurationForClient(room)));
        return descriptors;
    }

    /// <summary>The open Melee rooms and their players of each offered battlefield row of a 1201 (legacy: one prune per row).</summary>
    private static IReadOnlyList<(ushort Rooms, ushort Players)> OfferedCounts(
        IReadOnlyList<(byte Battlefield, byte Enemy)> offered, byte force)
    {
        if (ArenaRoomRegistry.RoomPages != RoomPagesTestingRule.Indexed)
            return offered.Select(offer =>
                ArenaRoomRegistry.Members(ArenaRoomRegistry.OpenRoomIds(room => MeleeVisible(room, offer.Battlefield, force))))
                .ToArray();
        return ArenaRoomRegistry.OpenMembers(offered
            .Select(offer => (Func<ArenaRoomRegistry.Room, bool>)(room => MeleeVisible(room, offer.Battlefield, force))).ToArray());
    }

    /// <summary>An 0809 with no room list open.</summary>
    private static bool StrayPage(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_strayPages != StrayRoomPagesTestingRule.EmptyPage || packet.Length < 7)
            return false;
        var count = packet[6];
        if (count > ArenaWireCodec.MaximumRoomPage || packet.Length != 7 + count * 4)
            return false;
        result = GameProtocolResult.One(ArenaWireCodec.BuildRoomPage(sequence, []));
        ConsoleLog.Info($"Game[{session.ConnectionId}] 0809 of {count} room id(s) with no room list open: answered with an empty page.");
        return true;
    }
}
