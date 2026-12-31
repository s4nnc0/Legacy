using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static partial class TownChat
{
    internal static ushort FromBattle(GameSessionContext session, byte[]? wanted, TellOutsider? last, ReadOnlySpan<byte> text,
        IGameRepository repository, out ScenePresence.ChatPeer? target)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        target = null;
        var roster = ScenePresence.ChatRoster(session.ConnectionId, out _);
        BattleTell.AddAway(roster);
        if (wanted is null)
            target = last is null ? null : ConnectionOf(roster, last);
        else
        {
            var reader = PeerRecords.Reader(repository);
            target = Login.SameName.Retail ? FindAt(roster, null, wanted, 0, reader, out var decided) : Find(roster, null, wanted, reader, out decided);
            if (!decided)
                return TellUnable;
            // testing.characterNames client10: the one whose longer stored name the client shows as this one, as for 0506.
            if (Login.CharacterNames.On && target is null) target = FindShown(roster, wanted, 0, reader);
        }
        if (target is not { } found)
            return TellUnknown;
        if (found.CharacterId == session.CharacterId)
            return TellUnable;
        var answer = Tell(session, wanted ?? last!.Label, text, repository, 0, found).Frames.SelectMany(frame => frame.Packets).FirstOrDefault();
        return answer is { Length: >= 8 } ? BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(6)) : TellLine;
    }

    /// <summary>
    /// The connection of a character, or the mark of its battle; one that has two for a moment is written to at the later, the one it plays
    /// by.
    /// </summary>
    private static ScenePresence.ChatPeer? ConnectionOf(List<ScenePresence.ChatPeer> roster, TellOutsider character)
    {
        ScenePresence.ChatPeer? found = null;
        foreach (var peer in roster)
            if (peer.CharacterId == character.CharacterId && peer.AccountId == character.AccountId && (found is not { } other || peer.ConnectionId > other.ConnectionId))
                found = peer;
        return found;
    }

    /// <summary>Whether a tell names its own character while the last one outside of that character's battle is known.</summary>
    private static bool MeansLastOutside(GameSessionContext session, ReadOnlySpan<byte> name, ushort origin, List<ScenePresence.ChatPeer> roster,
        IGameRepository reader, ref ScenePresence.ChatPeer? found)
    {
        if (BattleTell.LastOutside(session.CharacterId) is not { } last ||
            found?.CharacterId != session.CharacterId && !IsOwnName(reader.GetCharacter(session.AccountId, session.CharacterId), name, origin))
            return false;
        found = ConnectionOf(roster, last);
        return true;
    }

    private static bool IsOwnName(Character? own, ReadOnlySpan<byte> name, ushort origin)
    {
        if (own is null)
            return false;
        var (shown, from) = LineOf(own);
        return origin == from && name.Length == shown.Length && NameMatches(name, shown);
    }
}
