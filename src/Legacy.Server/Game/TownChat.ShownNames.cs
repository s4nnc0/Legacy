using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Login;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The lookups under testing.characterNames client10.</summary>
public static partial class TownChat
{
    /// <summary>
    /// <see cref="LabelOf"/> where it has at most ten letters, else the bare name: a line's name goes to buffers of ten letters too, and an
    /// origin without a text shows it bare.
    /// </summary>
    private static byte[] ShortLabelOf(Character character)
    {
        var label = LabelOf(character);
        return Encoding.UTF8.GetCharCount(label) <= CharacterNames.Letters ? label : Encoding.UTF8.GetBytes(CharacterNames.Wire(character.Name));
    }

    private static ScenePresence.ChatPeer? FindShown(List<ScenePresence.ChatPeer> roster, ReadOnlySpan<byte> wanted, ushort origin, IGameRepository reader)
    {
        ScenePresence.ChatPeer? best = null;
        var bestRank = NameOrigin.None;
        var several = false;
        var byOrigin = SameName.Retail;
        var cut = NameOrigin.MayBeCut(wanted);
        var text = NameOrigin.EndsInText(wanted);
        var reads = 0;
        foreach (var peer in roster)
        {
            if (!Names.TryGetValue((peer.AccountId, peer.CharacterId), out var known))
            {
                if (reads++ == TellReads)
                    return null;
                if (reader.GetCharacter(peer.AccountId, peer.CharacterId) is not { } character)
                    continue;
                Remember(peer.AccountId, peer.CharacterId, character);
                known = KnownOf(character);
            }
            if (byOrigin && NameMatches(wanted, known.Name) &&
                NameOrigin.Rank(wanted[known.Name.Length..], cut, text, origin, known.Origin, known.ServerId) != NameOrigin.None)
                return null;
            if (known.Name.Length <= CharacterNames.Letters)
                continue;
            var stored = Encoding.UTF8.GetString(known.Name);
            var shown = CharacterNames.Wire(stored);
            if (shown.Length == stored.Length || !NameMatches(wanted, Encoding.UTF8.GetBytes(shown)))
                continue;
            var rank = byOrigin
                ? NameOrigin.Rank(wanted[Encoding.UTF8.GetByteCount(shown)..], cut, text, origin, known.Origin, known.ServerId)
                : NameOrigin.BareName;
            if (rank == NameOrigin.None || rank < bestRank)
                continue;
            if (rank == bestRank)
            {
                several |= best is { } other && (other.AccountId, other.CharacterId) != (peer.AccountId, peer.CharacterId);
                continue;
            }
            best = peer;
            bestRank = rank;
            several = false;
        }
        return several ? null : best;
    }

    /// <summary>
    /// The open character a block request (040F) names by the ten letters it is shown with; null when none or several are, or when several
    /// stored characters have the name itself.
    /// </summary>
    internal static NamedCharacter? ShownAs(long connectionId, string wanted, ushort origin, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (SameName.Retail && NameOrigins.Supports(repository))
        {
            NameOrigin.Resolve(name => NameOrigins.Holders(repository, name), wanted, origin, mayBeCut: true, out var several);
            if (several.Count > 0)
                return null;
        }
        var reader = PeerRecords.Reader(repository);
        return FindShown(ScenePresence.ChatRoster(connectionId, out _), Encoding.UTF8.GetBytes(wanted), origin, reader) is { } peer &&
               reader.GetCharacter(peer.AccountId, peer.CharacterId) is { } character
            ? new NamedCharacter(character.AccountId, character.Id, character.Name, character.Origin)
            : null;
    }
}
