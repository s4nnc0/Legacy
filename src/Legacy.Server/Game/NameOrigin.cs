using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The origin a stored character is known by under testing.sameName retail: the one whose text the client shows after its name
/// (<see cref="OriginSuffix.Qualified(string, int, int)"/>).
/// </summary>
public static class NameOrigin
{
    /// <summary>The characters "/r" keeps of a received name.</summary>
    public const int ReplyNameCharacters = 10;

    /// <summary>
    /// What a wanted name is for a character of that name, the later the better: nothing, its name with no origin asked for, its text cut
    /// short, its text whole, its name with its origin.
    /// </summary>
    public const int None = 0, BareName = 1, CutText = 2, WholeText = 3, NameAlone = 4;

    private static readonly byte[][] Texts = [.. OriginSuffix.Origins.Select(origin => Encoding.ASCII.GetBytes(OriginSuffix.TextFor(origin)!))];

    /// <summary>Whether the creation screen offers <paramref name="origin"/>.</summary>
    public static bool IsCreatable(int origin) => origin is >= TownChat.FirstOrigin and <= TownChat.LastOrigin;

    public static int Of(int origin, int serverId)
    {
        if (OriginSuffix.TextFor(origin) is not null)
            return origin;
        var text = TextOf(origin, serverId);
        return OriginSuffix.Origins.FirstOrDefault(other => OriginSuffix.TextFor(other) == text);
    }

    /// <summary>The text after the '.' of <see cref="OriginSuffix.Qualified(string, int, int)"/>.</summary>
    public static string TextOf(int origin, int serverId) => OriginSuffix.Qualified("", origin, serverId)[1..];

    public static int Rank(ReadOnlySpan<byte> tail, bool cut, bool text, int wire, int origin, int serverId)
    {
        if (wire != 0 && wire != Of(origin, serverId))
            return None;
        if (tail.IsEmpty)
            return wire != 0 ? NameAlone : text ? None : BareName;
        if (tail[0] != (byte)'.')
            return None;
        var own = Encoding.ASCII.GetBytes(TextOf(origin, serverId));
        var asked = tail[1..];
        if (Ascii.EqualsIgnoreCase(asked, own))
            return WholeText;
        return cut && asked.Length < own.Length && Ascii.EqualsIgnoreCase(asked, own.AsSpan(0, asked.Length)) ? CutText : None;
    }

    public static bool EndsInText(ReadOnlySpan<byte> wanted)
    {
        var dot = wanted.LastIndexOf((byte)'.');
        if (dot <= 0)
            return false;
        foreach (var text in Texts)
            if (Ascii.EqualsIgnoreCase(wanted[(dot + 1)..], text))
                return true;
        return false;
    }

    /// <summary>Whether the client may have cut <paramref name="wanted"/>: at 30 bytes in 03:0F, at 10 characters in a reply.</summary>
    public static bool MayBeCut(ReadOnlySpan<byte> wanted) =>
        wanted.Length == OriginSuffix.NameBytes || Encoding.UTF8.GetCharCount(wanted) == ReplyNameCharacters;

    public static NameHolder? Resolve(Func<string, IReadOnlyList<NameHolder>?> holders, string wanted, int wire, bool mayBeCut,
        out IReadOnlyList<NameHolder> several)
    {
        ArgumentNullException.ThrowIfNull(holders);
        ArgumentNullException.ThrowIfNull(wanted);
        several = [];
        var bytes = Encoding.UTF8.GetBytes(wanted);
        var cut = mayBeCut && MayBeCut(bytes);
        var text = EndsInText(bytes);
        var dot = wanted.LastIndexOf('.');
        var ranked = new List<(NameHolder Holder, int Rank)>();
        foreach (var length in dot > 0 ? [wanted.Length, dot] : new[] { wanted.Length })
        {
            var tail = Encoding.UTF8.GetBytes(wanted[length..]);
            ranked.AddRange((holders(wanted[..length]) ?? [])
                .Select(holder => (holder, Rank(tail, cut, text, wire, holder.Origin, holder.ServerId))).Where(item => item.Item2 != None));
        }
        if (ranked.Count == 0)
            return null;
        var best = ranked.Max(item => item.Rank);
        var found = ranked.Where(item => item.Rank == best).Select(item => item.Holder).ToArray();
        if (found.Length == 1)
            return found[0];
        several = found;
        return null;
    }

    /// <summary>"name.text" of each, by origin (a refusal's list).</summary>
    public static string[] Listed(IEnumerable<NameHolder> holders) =>
        [.. holders.OrderBy(holder => Of(holder.Origin, holder.ServerId)).ThenBy(holder => holder.CharacterId)
            .Select(holder => OriginSuffix.Qualified(holder.Name, holder.Origin, holder.ServerId))];
}
