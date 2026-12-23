using System.Buffers.Binary;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The tell lookup under testing.sameName retail: one of several characters of a name by its origin (<see cref="NameOrigin"/>).
/// </summary>
public static partial class TownChat
{
    /// <summary>
    /// The origin of a tell request [op][seq][name NUL][u16 origin][text NUL] whose name is <paramref name="nameLength"/> bytes.
    /// </summary>
    internal static ushort OriginOf(ReadOnlySpan<byte> packet, int nameLength) =>
        BinaryPrimitives.ReadUInt16BigEndian(packet[(6 + nameLength + 1)..]);

    private static ScenePresence.ChatPeer? FindAt(List<ScenePresence.ChatPeer> roster, ScenePresence.ChatPeer? own,
        ReadOnlySpan<byte> wanted, ushort origin, IGameRepository reader, out bool decided)
    {
        decided = true;
        ScenePresence.ChatPeer? best = null;
        var bestRank = NameOrigin.None;
        var several = false;
        var cut = NameOrigin.MayBeCut(wanted);
        var text = NameOrigin.EndsInText(wanted);
        List<ScenePresence.ChatPeer>? unread = null;
        foreach (var peer in roster)
        {
            if (!Names.TryGetValue((peer.AccountId, peer.CharacterId), out var known))
            {
                (unread ??= []).Add(peer);
                continue;
            }
            if (Decides(peer, known, wanted))
                return best;
        }
        var scene = own is { SceneKey: not 0 } mine ? mine.SceneKey : 0;
        var reads = 0;
        foreach (var near in new[] { true, false })
        {
            foreach (var peer in unread ?? [])
            {
                if ((scene != 0 && peer.SceneKey == scene) != near)
                    continue;
                if (reads == TellReads)
                {
                    decided = false;
                    return several ? null : best;
                }
                reads++;
                var character = reader.GetCharacter(peer.AccountId, peer.CharacterId);
                if (character is null)
                    continue;
                Remember(peer.AccountId, peer.CharacterId, character);
                if (Decides(peer, KnownOf(character), wanted))
                    return best;
            }
        }
        return several ? null : best;

        // Whether this character is the one, whatever the rest are: its name alone with the origin of the request.
        bool Decides(ScenePresence.ChatPeer peer, Known known, ReadOnlySpan<byte> asked)
        {
            if (!NameMatches(asked, known.Name))
                return false;
            var rank = NameOrigin.Rank(asked[known.Name.Length..], cut, text, origin, known.Origin, known.ServerId);
            if (rank == NameOrigin.None || rank < bestRank)
                return false;
            if (rank == bestRank)
            {
                several |= best is { } other && (other.AccountId, other.CharacterId) != (peer.AccountId, peer.CharacterId);
                return false;
            }
            best = peer;
            bestRank = rank;
            several = false;
            return rank == NameOrigin.NameAlone;
        }
    }
}
