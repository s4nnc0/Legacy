using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The emotes of Battle Preparations (<see cref="EmotesTestingRule"/> retail and all).</summary>
public static partial class TownEmote
{
    /// <summary>The emote of context 2 and its line.</summary>
    public const ushort RoomEmoteRequest = 0x0577, RoomEmoteHeard = 0x6A77;

    /// <summary>0577 of a member of a room; false for a connection in no room, whose request is left.</summary>
    private static bool SayInRoom(GameSessionContext session, ReadOnlySpan<byte> packet, EmotesTestingRule rule, IGameRepository repository,
        ref GameProtocolResult result)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0 || !ArenaRoomRegistry.TryFind(session, out var room, out var member))
            return false;
        if (!TryEmote(packet, out var emote, out var target, out var text))
        {
            Refused(session, RoomEmoteRequest, $"({packet.Length} B) is not [seq][target NUL][text NUL][u16 emote][u16 origin] of at " +
                $"most 0x{LongestRequest:X} bytes");
            return true;
        }
        if (room.Phase == ArenaRoomRegistry.RoomPhase.Launched || member.Phase != ArenaRoomRegistry.MemberPhase.Described)
            return true;
        target = Whole(target, TextBytes);
        text = Whole(text, TextBytes);
        if (emote == FreeText ? text.IsEmpty : !IdsOf(rule).Contains(emote))
        {
            Refused(session, RoomEmoteRequest, $"emote 0x{emote:X2} is not served in a room ({rule})");
            return true;
        }
        if (!Allowed.GetValue(session, static _ => new Allowances()).Emotes.Admit(Clock()))
        {
            Interlocked.Increment(ref _over);
            return true;
        }
        var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Refused(session, RoomEmoteRequest, "of a character that is not read");
            return true;
        }
        var line = BuildHeard(GameWireCodec.PlayerEntityId, emote, Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(character.Name)), target, text);
        BinaryPrimitives.WriteUInt16BigEndian(line, RoomEmoteHeard);
        BinaryPrimitives.WriteInt32BigEndian(line.AsSpan(2), 0);
        foreach (var listener in ArenaRoomRegistry.Members(room))
        {
            if (listener.ConnectionId == session.ConnectionId || listener.Phase != ArenaRoomRegistry.MemberPhase.Described ||
                listener.Team != member.Team)
                continue;
            if (Friends.Blocks && FriendsChat.Blocked(repository, new FriendKey(session.AccountId, session.CharacterId),
                    new FriendKey(listener.Account, listener.Character), session.ConnectionId))
                continue;
            ScenePresence.TryPush(listener.ConnectionId, [line], null);
        }
        Interlocked.Increment(ref _emotes);
        result = GameProtocolResult.One(line);
        return true;
    }

    /// <summary>Whether /trick (0x39) is answered.</summary>
    private static bool TrickServed(GameSessionContext session, EmotesTestingRule rule, ReadOnlySpan<byte> target) =>
        rule == EmotesTestingRule.All && !target.IsEmpty &&
        session.Lieutenants.IsActiveInScene(LieutenantHouse.CompanionEntityId, session.CurrentSceneKey);
}
